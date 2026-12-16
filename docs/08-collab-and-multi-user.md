# 08 — Collaborative Rooms (Shared 3D Collab)

## 1. Purpose

AvaTrack today is single-user: it renders one avatar locally and sends it to OBS over Spout2.

This document plans a **collab mode** — multiple VTubers appearing together in one stream, in the spirit of [ColaV](https://colav.app/) — as **Milestone 5**, after M3 (Studio UI) and M4 (hardening/release).

The important difference from ColaV is the architecture, not the feature:

| | ColaV | AvaTrack collab |
| :--- | :--- | :--- |
| What travels | Composite **video** of each participant's captured window | **Pose/expression data** only |
| Chroma key | Required (green screen or window capture) | Not needed — real 3D and real alpha |
| Avatar files | Stay local to each participant | Stay local to each participant (same) |
| Composition | 2D layout of video tiles | Real 3D scene with one camera per client |
| Voice | Not carried (Discord) | Not carried (Discord) |

Because the scene is genuinely 3D, guests can stand in a shared space, be lit consistently, and every client can frame its own shot — none of which is possible when compositing captured video rectangles.

---

## 2. Goals and non-goals

### Goals
1. **4-person rooms** (1 host + 3 guests) joined by a room code.
2. Everyone's avatar appears in everyone's scene, driven live by that person's tracking.
3. Each person's **calibration stays on their own machine** (see §4.3).
4. Host controls composition by default; guests may output their own camera view when the host allows it.
5. Runs against a **self-hosted relay** on modest ARM hardware (Armbian), reachable over the internet.
6. Does not regress the single-user path: collab is additive and off by default.

### Non-goals (deliberately out of scope for M5)
- **Voice chat.** Participants use Discord, exactly as ColaV expects.
- **Avatar file transfer.** Avatars are never uploaded or redistributed (§5).
- **Video compositing of captured windows.** Planned as Milestone 6 (§12).
- **More than 4 participants**, or audience/viewer roles.
- **VMC/OSC interop.** VMC receive is a local tracking input (built in M3); it is not a collab transport (§13).
- Recording, moderation logs, accounts, or persistent rooms.

---

## 3. Architecture

```text
        Host machine                         Relay (Armbian)                  Guest machine
 +------------------------+            +----------------------+          +------------------------+
 | AvaTrack               |            | .NET 8 WebSocket     |          | AvaTrack               |
 |  Local avatar  ────────┼── pose ───>|  room registry       |<─ pose ──┼────────  Local avatar  |
 |  Remote avatars #1..#3 |<─ pose ────|  slot assignment     |── pose ─>|  Remote avatars #0..#3 |
 |  Stage + Camera        |            |  fan-out + snapshot  |          |  Stage + Camera        |
 |  Spout2 -> OBS         |            |  (no rendering)      |          |  Spout2 -> OBS         |
 +------------------------+            +----------------------+          +------------------------+
```

### 3.1 Components

| Component | Location | Responsibility |
| :--- | :--- | :--- |
| `AvaTrack.Collab.Protocol` | `unity-app/Assets/AvaTrack/Collab/Protocol/` and shared by the relay | Single definition of the wire format; encode/decode; version negotiation. Target `netstandard2.1` so both Unity 6 and .NET 8 consume it. |
| `AvaTrack.Collab` | `unity-app/Assets/AvaTrack/Collab/` | Client: connection lifecycle, room state, pose send/receive, remote avatar spawning, interpolation. |
| Relay | `relay/` (repo root, new) | Room registry, slot assignment, message fan-out, late-join snapshots, admin command relay. **Never decodes pose payloads beyond the envelope.** |
| Deployment | `relay/docker-compose.yml` + `Caddyfile` | Multi-arch image (`linux/amd64`, `linux/arm64`) with automatic TLS. |

### 3.2 Why a relay and not WebRTC

Pose traffic is ~27 kB/s per guest (§6.2), so bandwidth is irrelevant and the hard parts are NAT traversal and operability. A WebSocket relay:

- works behind any consumer NAT with **no STUN/TURN**;
- needs no per-peer connection management (3 guests = 3 sockets, not 3 peer links);
- makes late-join snapshots trivial (the relay holds the latest frame);
- is debuggable with `websocat`, and auditable on your own box.

Unity 6 ships `System.Net.WebSockets.ClientWebSocket` in the .NET Standard 2.1 profile, so **no new Unity package is required** for the client.

### 3.3 Why not NDI / Spout2

Spout2 is same-machine only (shared GPU handles), so it cannot carry a remote peer. NDI is LAN-oriented, needs the NDI SDK, and would carry video — a completely different (and heavier) design. Both are the right tools for *Milestone 6 video mode*, not for pose streaming.

---

## 4. Data model

### 4.1 What is transmitted

Each participant is authoritative for **their own** avatar. Clients send what M1 already produces:

- `UnifiedFaceFrame` — 52 ARKit blendshapes, head rotation/position, left/right eye rotations, confidence
- `UnifiedUpperBodyFrame` — spine/chest/neck/head, shoulders/arms, and both `HandPoseFrame`s (15 finger rotations each)

Receivers apply these through the same `IAvatarAdapter.ApplyFace` / `ApplyUpperBody` path used locally, so remote avatars behave identically — same spring bones, same FX, same face-tier rules.

### 4.2 Authoritative model

| State | Authority |
| :--- | :--- |
| Own pose / expressions | The participant (client-authoritative) |
| Slot assignment, stage, room lock, per-guest camera permission | The host |
| Message ordering and timestamps | The relay (server-stamped) |

There is **no server-side simulation**. The relay is a dumb, ordered fan-out.

### 4.3 Calibration stays local

AvaTrack sends *normalized* frames. Per-avatar range sliders, 1-click calibration and the observed-expression min/max all live in the sender's `AvatarProfileData` and are applied **before** transmission.

Consequence: nobody's calibration offsets, and nobody's raw webcam quality metrics, ever leave their machine. It also means a guest's face looks the way *they* tuned it, on every client.

---

## 5. Avatar files and matching

Every client must render every other avatar locally, so **each participant supplies the other participants' files themselves** — the VRChat model. Nothing is uploaded, which sidesteps VRChat avatar licensing entirely.

**Matching key**: a stable `avatarId`

- `.avatrack` → `manifest.avatarId`
- `.vrm` → file name stem (no intrinsic id exists)

Normalization: trimmed, lowercased, compared case-insensitively.

**When a file is missing** (chosen behaviour): render a **placeholder** — a neutral capsule with the guest's display name — and surface a precise prompt naming the exact file needed. The room keeps working; one missing file never blocks a session.

---

## 6. Wire protocol

### 6.1 Envelope

WebSocket **binary** frames. Common header, little-endian:

| Field | Type | Notes |
| :--- | :--- | :--- |
| `magic` | `uint16` | `0x4154` ("AT") — cheap sanity check |
| `protocolVersion` | `uint16` | Starts at `1`; relay rejects mismatched majors |
| `messageType` | `uint8` | See §6.3 |
| `senderSlot` | `uint8` | Filled/validated by the relay |
| `serverTicks` | `int64` | Relay monotonic clock on fan-out |
| `payloadLength` | `uint16` | Followed by the payload |

### 6.2 Message types

| Type | Direction | Purpose |
| :--- | :--- | :--- |
| `Hello` | client → relay | Protocol version, display name, `avatarId`, resume token |
| `Welcome` | relay → client | Slot, room code, participant list, host-slot flag |
| `Pose` | client → relay → all | Face + upper-body frame at 30 Hz |
| `RoomState` | relay → all | Participants, slots, avatar ids, permissions, lock flag |
| `Admin` | host → relay → all | Kick, lock, grant/revoke own-camera, reassign slot |
| `Bye` | either | Graceful leave |

### 6.3 Cadence and size

- Pose **sent at 30 Hz**, independent of render rate (render at 60/90, send at 30).
- Payload ≈ **0.9 kB/frame** uncompressed (52 × `float32` + ~28 quaternions + 2 hand poses), i.e. **≈ 27 kB/s ≈ 215 kbps per guest**, under 1 Mbps for a 4-person room.
- Optional optimisation if ever needed: half-precision (`float16`) rotations, halving the payload. Not planned for M5.
- Relay keeps only the **latest** pose per slot, which is what makes late join cheap.

### 6.4 Interpolation and clock

- Each pose is stamped `serverTicks` by the relay.
- Receivers buffer **100 ms** and interpolate between the two surrounding samples (slerp for rotations, lerp for blendshapes).
- Samples older than **200 ms** are discarded and the remote avatar holds its last pose, so a stalled guest freezes rather than jitters.
- Client↔server clock offset is estimated from the `Welcome`/`Pose` round trip; the One-Euro filtering already in `AvaTrack.Core` runs *after* interpolation, so smoothing stacks sensibly.

---

## 7. Rooms, slots and stage

- Room code: 6 characters, base32 (no ambiguous `0/O/1/I`), generated by the relay.
- **Slot 0 is the host**; guests take 1–3. A guest is assigned the lowest free slot.
- Late join: a full snapshot — `RoomState` plus the latest pose of every participant — so late arrivals are correct on frame one.
- Reconnect: a `resumeToken` returns the participant to their previous slot if it is still held for them (30 s grace).

### 7.1 Stage

The host picks a **stage preset** (arc, row, circle — all facing camera) and can **nudge** each avatar's position and rotation. Presets are saved with the room profile, not per avatar.

### 7.2 Camera and output permission

- Default: **host camera**. The host's camera pose is broadcast (~10 Hz) and guests frame their output from it.
- The host may grant `canUseOwnCamera` **per guest**. A granted guest can switch to their own camera and Spout2 that view to their own OBS.
- Everyone can always see the scene locally; permission only decides what may be **sent to OBS**.

---

## 8. Session lifecycle

1. Host creates a room → relay returns a code → host shares the code.
2. Guest enters the code → `Hello` with display name + `avatarId`.
3. Relay assigns a slot, broadcasts `RoomState`; existing clients resolve the new avatar file or show a placeholder.
4. Pose exchange begins; each client spawns adapters for avatars it has not seen.
5. On leave/kick, the slot frees, remote adapters are disposed, and the bundle is unloaded.

---

## 9. Moderation and security

- **Access**: room code only (chosen). Codes are 6 chars from a 32-char alphabet (~1.07 × 10⁹ combinations) and expire with the room; the relay rate-limits join attempts to blunt brute force.
- **Transport**: `wss://` via Caddy + Let's Encrypt. No participant credentials or personal data are transmitted; display names and avatar ids only.
- **Host powers**: kick, lock the room, grant/revoke own-camera output. Host commands are validated server-side against the slot recorded as host.
- **Trust boundary**: the relay parses only the envelope; malformed payloads are dropped without affecting other rooms.
- Sessions are **not** recorded and messages are **not** persisted beyond the latest-pose cache.

---

## 10. Deployment (self-hosted on Armbian)

```text
relay/
├── Dockerfile              # multi-arch: linux/amd64, linux/arm64
├── docker-compose.yml      # relay + caddy
├── Caddyfile               # auto TLS for the relay domain
└── README.md               # router port-forward, DNS, first-run steps
```

**Sizing**: one relay process handles a 4-person room at < 1 Mbps and a few percent of one core; an SBC is far beyond sufficient. Memory is dominated by the latest-pose cache (kilobytes).

**Exposure**: chosen path is **port forward 443 → Caddy auto-TLS** with a domain pointed at the home IP.

Notes for the deployment README:
- `HOME_IP` changes require DNS updates — mention a DDNS option.
- ISP CGNAT will break port forwarding; the documented fallback is Cloudflare Tunnel.
- `ws://` is technically usable for internal testing since AvaTrack is a native client (no browser mixed-content rules), but the shipped default is `wss://`.
- Health endpoint (`/healthz`) plus a minimal structured log with room codes redacted from long-term storage.

---

## 11. Performance budget

M4 targets `< 8 ms` Unity frame time at 1080p60. Collab renders up to 4 avatars, which is the single largest risk. Budget:

| Item | Target |
| :--- | :--- |
| 4 avatars, face + spring bones | ≤ 5 ms CPU |
| Pose decode + interpolation (3 peers) | ≤ 0.2 ms |
| Network send/receive | ≤ 0.1 ms |
| Rendering | unchanged from single-user + 3 skinned meshes |

Mitigations if needed: render distant guests at reduced spring-bone iteration, skip spring updates for off-camera avatars, and cap simultaneous shadow casters.

---

## 12. Milestone 6 — Video compositing (planned, not built)

Kept on the roadmap for guests who do not share avatar files. Sketch:

- Transparent or chroma-keyed video per guest, composited into 2D layout templates like ColaV.
- Alpha strategy in order of preference: **VP9/AV1 alpha** → **separate alpha mask stream** → **chroma key** (ColaV's approach, simplest and works with any codec).
- Reuses the existing alpha-preserving capture camera and Spout2 sink from M0.

M5 is designed not to block this: the protocol is versioned, and the room/slot model is transport-agnostic.

---

## 13. Relationship to other milestones

| Item | Interaction |
| :--- | :--- |
| **M1 tracking** | Provides `UnifiedFaceFrame` / `UnifiedUpperBodyFrame` verbatim; no changes needed. |
| **M2 avatar layer** | `AvaTrackAvatarHost` and both adapters are reused per remote avatar. Need a multi-avatar owner above the host (§M5.3). |
| **M3 UI** | Rooms are a new top-level mode; the side panel gains a "Collab" entry. |
| **M3 VMC receive** | Already built as a tracking input. Stays independent; collab does not depend on it and does not replace it. |
| **M4 hardening** | Collab must not degrade the single-user frame budget; perf pass is M5.6. |

---

## 14. Milestone 5 slices and acceptance criteria

| Slice | Deliverable | Accepted when |
| :--- | :--- | :--- |
| **M5.0** | `AvaTrack.Collab.Protocol` + relay + Docker/Caddy | Protocol round-trip unit tests pass outside Unity; two clients exchange a heartbeat through a relay on the Armbian box over `wss://`. |
| **M5.1** | Join by code, 4 slots, avatar matching, placeholder | Two machines join a room; each resolves the other's `avatarId`; a deliberately missing file shows a placeholder and a correct prompt. |
| **M5.2** | Pose streaming, interpolation, late-join snapshot | A guest's head turn appears on the host within one 100 ms buffer; a late joiner is correct on their first rendered frame. |
| **M5.3** | Remote avatar spawn/apply/recycle | Remote avatars show tracking, spring bones and FX; leaving disposes the adapter and unloads the bundle without leaks. |
| **M5.4** | Stage presets, nudge, host camera, per-guest output permission | Host frames the shot; guests follow by default; a granted guest can output their own camera. |
| **M5.5** | Kick, lock, reconnect, status UI | Kicked guest is removed everywhere; reconnect within 30 s returns to the same slot. |
| **M5.6** | 4-avatar performance pass | 4 avatars + tracking hold the M4 frame budget at 1080p60 on the reference machine. |

**Verification approach** (consistent with M0–M2): headless suites for protocol codec round-trip, slot assignment, snapshot and interpolation deterministic replay; plus a relay integration test that starts the real relay process and drives two synthetic clients. Interactive multi-machine checks stay manual by nature.

---

## 15. Risks and mitigations

| Risk | Severity | Mitigation |
| :--- | :--- | :--- |
| 4 avatars blow the 8 ms frame budget | High | M5.6 gate; spring-bone iteration LOD; measure before shipping. |
| ISP CGNAT blocks the port forward | Medium | Documented Cloudflare Tunnel fallback. |
| Avatar id mismatch (renamed file, different export) | Medium | Normalization + exact prompt naming the expected id; placeholder rather than failure. |
| Clock drift causes visible desync | Medium | Server-stamped ticks + 100 ms interpolation buffer + hold-last-pose on stall. |
| Relay becomes an abuse vector | Medium | Envelope-only parsing, per-room isolation, join rate limiting, no persistence. |
| Unity's `ClientWebSocket` behaves poorly on some Windows stacks | Low | Protocol lib is transport-agnostic; swap in a maintained client library without touching the wire format. |
| Home relay uptime/ISP churn | Low | Docker restart policy + health check; acceptable for internal use. |

---

## 16. Explicitly deferred

- Voice, recording, accounts, persistent rooms, >4 participants, viewer roles.
- Avatar transfer between participants.
- VMC/OSC guests.
- Video compositing (Milestone 6).

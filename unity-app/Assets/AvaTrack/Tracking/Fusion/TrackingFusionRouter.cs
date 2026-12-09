using System;
using AvaTrack.Core.Tracking;
using AvaTrack.Tracking.Calibration;
using AvaTrack.Tracking.MediaPipe;
using UnityEngine;

namespace AvaTrack.Tracking.Fusion
{
    /// <summary>
    /// Combines webcam MediaPipe, iFacialMocap UDP, and uLipSync audio into smoothed unified frames.
    /// Supports WebcamOnly, IPhoneOnly, and Hybrid mode (with automatic face failover on iPhone dropout).
    /// </summary>
    public sealed class TrackingFusionRouter : ITrackingFusionRouter
    {
        private const double IPhoneStaleThresholdSeconds = 0.15;

        private readonly IFaceTrackingSource _webcamFace;
        private readonly IFaceTrackingSource _iphoneFace;
        private readonly IBodyTrackingSource _webcamBody;
        private readonly ILipSyncSource _lipSync;
        private readonly CalibrationController _calibration;
        private readonly AwayModeController _awayMode = new AwayModeController();

        private readonly UnifiedFaceFrame _rawFace = new UnifiedFaceFrame();
        private readonly UnifiedFaceFrame _webcamFaceScratch = new UnifiedFaceFrame();
        private readonly UnifiedFaceFrame _iphoneFaceScratch = new UnifiedFaceFrame();
        private readonly UnifiedUpperBodyFrame _rawBody = new UnifiedUpperBodyFrame();

        // Filter bank
        private readonly OneEuroFilter[] _faceFilters = new OneEuroFilter[(int)ArkitBlendshape.Count];
        private readonly OneEuroFilterQuaternion _headRotFilter = new OneEuroFilterQuaternion();
        private readonly OneEuroFilterVector3 _headPosFilter = new OneEuroFilterVector3();
        private readonly OneEuroFilterQuaternion _leftEyeFilter = new OneEuroFilterQuaternion();
        private readonly OneEuroFilterQuaternion _rightEyeFilter = new OneEuroFilterQuaternion();

        private readonly OneEuroFilterQuaternion _spineFilter = new OneEuroFilterQuaternion();
        private readonly OneEuroFilterQuaternion _chestFilter = new OneEuroFilterQuaternion();
        private readonly OneEuroFilterQuaternion _neckFilter = new OneEuroFilterQuaternion();
        private readonly OneEuroFilterQuaternion _bodyHeadFilter = new OneEuroFilterQuaternion();
        private readonly OneEuroFilterVector3 _rootPosFilter = new OneEuroFilterVector3();

        private readonly OneEuroFilterQuaternion _lShoulderFilter = new OneEuroFilterQuaternion();
        private readonly OneEuroFilterQuaternion _lUpperArmFilter = new OneEuroFilterQuaternion();
        private readonly OneEuroFilterQuaternion _lLowerArmFilter = new OneEuroFilterQuaternion();
        private readonly OneEuroFilterQuaternion _lWristFilter = new OneEuroFilterQuaternion();

        private readonly OneEuroFilterQuaternion _rShoulderFilter = new OneEuroFilterQuaternion();
        private readonly OneEuroFilterQuaternion _rUpperArmFilter = new OneEuroFilterQuaternion();
        private readonly OneEuroFilterQuaternion _rLowerArmFilter = new OneEuroFilterQuaternion();
        private readonly OneEuroFilterQuaternion _rWristFilter = new OneEuroFilterQuaternion();

        private readonly HandFilterBank _leftHandFilters = new HandFilterBank();
        private readonly HandFilterBank _rightHandFilters = new HandFilterBank();
        private readonly TrackStabilizer _leftHandPresence = new TrackStabilizer();
        private readonly TrackStabilizer _rightHandPresence = new TrackStabilizer();
        private readonly TrackStabilizer _leftArmPresence = new TrackStabilizer();
        private readonly TrackStabilizer _rightArmPresence = new TrackStabilizer();
        private Quaternion _lUpperHeld = RestLeftUpperArm, _lLowerHeld = Quaternion.identity, _lShoulderHeld = Quaternion.identity;
        private Quaternion _rUpperHeld = RestRightUpperArm, _rLowerHeld = Quaternion.identity, _rShoulderHeld = Quaternion.identity;

        // Dead zone (docs/03): micro-shake below these is ignored while still; real motion passes minus the threshold.
        public const float HeadDeadZoneDegrees = 0.3f;
        public const float EyeDeadZoneDegrees = 0.5f;
        public const float HeadPositionDeadZone = 0.0015f;
        public const float BlendshapeDeadZone = 0.015f;

        /// <summary>Relaxed arms-down pose used when an arm leaves the frame (same as iPhone-only mode).</summary>
        public static readonly Quaternion RestLeftUpperArm = Quaternion.Euler(0f, 0f, 65f);
        public static readonly Quaternion RestRightUpperArm = Quaternion.Euler(0f, 0f, -65f);

        private bool _faceHeld;
        private readonly float[] _heldBlendshapes = new float[(int)ArkitBlendshape.Count];
        private Quaternion _heldHead = Quaternion.identity, _heldLeftEye = Quaternion.identity, _heldRightEye = Quaternion.identity;
        private Vector3 _heldHeadPos;

        public bool UseDeadZone { get; set; } = true;

        /// <summary>Glides output between camera samples (see FrameInterpolator).</summary>
        public FrameInterpolator Interpolator { get; } = new FrameInterpolator();

        /// <summary>Webcam expression strength (1 = full); see FaceShaping. iPhone faces are left as they are.</summary>
        public float FaceStrength { get; set; } = 1f;

        /// <summary>Set to re-zero head and body to the current pose on the next tick (the re-center hotkey).</summary>
        public bool RecenterRequested { get; set; }
        /// <summary>Slowly adopt a new resting head position after ~10 s of sitting still in it.</summary>
        public bool AutoRezero { get; set; }
        private double _lastTickTime = -1;

        /// <summary>Optional VMC input (face and body). In Auto it wins over iPhone and webcam while it sends.</summary>
        public IFaceTrackingSource VmcFace { get; set; }
        public IBodyTrackingSource VmcBody { get; set; }
        /// <summary>True while this frame's face came from VMC.</summary>
        public bool UsingVmcFace { get; private set; }
        public bool UsingVmcBody { get; private set; }

        /// <summary>Expression capture in progress (fed with raw, uncalibrated face frames).</summary>
        public ExpressionCapture Capture { get; set; }

        /// <summary>Multiplier on head rotation after calibration (1 = as tracked).</summary>
        public float HeadRange { get; set; } = 1f;

        private ResponsivenessPreset _responsiveness = ResponsivenessPreset.Snappy;
        private double _lastIphonePacketTime = -999.0;
        private double _lastIphoneStampSeen = -999.0;
        private double _lastAnyTrackingTime = -999.0;

        public TrackingSourceMode ActiveMode { get; set; } = TrackingSourceMode.WebcamOnly;
        public MotionStylePreset MotionStyle { get; set; } = MotionStylePreset.Normal;
        public LipSyncBlendMode LipSyncMode { get; set; } = LipSyncBlendMode.MaxBlend;
        public bool IsAwayModeActive
        {
            get => _awayMode.IsAwayModeActive;
            set => _awayMode.IsAwayModeActive = value;
        }
        public bool IsUsingIPhoneFailover { get; private set; }
        public float AwayBlendWeight => _awayMode.AwayBlendWeight;

        public float CustomTorsoMultiplier { get; set; } = 1.0f;
        public float CustomZDepthMultiplier { get; set; } = 1.0f;

        public ResponsivenessPreset Responsiveness
        {
            get => _responsiveness;
            set
            {
                if (_responsiveness != value)
                {
                    _responsiveness = value;
                    ApplyResponsivenessToFilters(value);
                }
            }
        }

        public TrackingFusionRouter(
            IFaceTrackingSource webcamFace,
            IFaceTrackingSource iphoneFace,
            IBodyTrackingSource webcamBody,
            ILipSyncSource lipSync,
            CalibrationController calibration = null)
        {
            _webcamFace = webcamFace;
            _iphoneFace = iphoneFace;
            _webcamBody = webcamBody;
            _lipSync = lipSync;
            _calibration = calibration ?? new CalibrationController();

            for (int i = 0; i < _faceFilters.Length; i++)
            {
                _faceFilters[i] = new OneEuroFilter();
            }
            ApplyResponsivenessToFilters(_responsiveness);
        }

        public void Tick(double currentTimeSeconds, UnifiedFaceFrame outFace, UnifiedUpperBodyFrame outBody)
        {
            _now = currentTimeSeconds;
            bool hasFace = ResolveFaceSource(currentTimeSeconds);
            bool hasBody = ResolveBodySource();

            if (hasFace || hasBody)
            {
                _lastAnyTrackingTime = currentTimeSeconds;
            }

            // Sample active calibration sessions before applying offsets
            if (hasFace) Capture?.Feed(_rawFace, currentTimeSeconds);
            if (_calibration.IsQuickCalibrating)
            {
                _calibration.SampleQuickCalibration(_rawFace, _rawBody, currentTimeSeconds);
            }
            else if (_calibration.IsFaceRangeCalibrating)
            {
                _calibration.SampleFaceRange(_rawFace, currentTimeSeconds);
            }

            if (RecenterRequested && (hasFace || hasBody))
            {
                RecenterRequested = false;
                _calibration.CaptureNeutralBaseline(_rawFace, _rawBody);
            }
            if (AutoRezero && hasFace && !_calibration.IsQuickCalibrating)
            {
                _calibration.AutoRezero(_rawFace.HeadRotation, _lastTickTime > 0 ? (float)(currentTimeSeconds - _lastTickTime) : 0f);
            }
            _lastTickTime = currentTimeSeconds;

            _calibration.ApplyCalibration(_rawFace, _rawBody);

            // The face model's head turn is far better than the body model's nose/ear estimate: when both run,
            // the face drives neck and head (neck takes about a third).
            if (hasFace && !Mathf.Approximately(HeadRange, 1f)) _rawFace.HeadRotation = ScaleQuaternion(_rawFace.HeadRotation, HeadRange);
            if (hasFace && hasBody && ActiveMode != TrackingSourceMode.IPhoneOnly)
            {
                Quaternion neck = Quaternion.Slerp(Quaternion.identity, _rawFace.HeadRotation, 0.35f);
                _rawBody.NeckRotation = neck;
                _rawBody.HeadRotation = Quaternion.Inverse(neck) * _rawFace.HeadRotation;
            }
            bool webcamFace = ActiveMode == TrackingSourceMode.WebcamOnly || IsUsingIPhoneFailover;
            if (hasFace && webcamFace)
            {
                FaceShaping.Apply(_rawFace.Blendshapes, FaceStrength);
                _rawFace.Blendshapes[(int)ArkitBlendshape.EyeBlinkLeft] = FaceKit.EyeOpenCorrection(_rawFace.Blendshapes[(int)ArkitBlendshape.EyeBlinkLeft]);
                _rawFace.Blendshapes[(int)ArkitBlendshape.EyeBlinkRight] = FaceKit.EyeOpenCorrection(_rawFace.Blendshapes[(int)ArkitBlendshape.EyeBlinkRight]);
            }
            if (!hasFace && outFace != null && TryMicOnlyFace())
            {
                hasFace = true; // face lost but you're talking: hold the last face and let the mic move the mouth
            }
            else if (hasFace) CrossFadeFaceSource(currentTimeSeconds);
            ApplyLipSyncBlend(_rawFace);
            ApplyMotionStyle(_rawFace, _rawBody);

            if (outFace != null && hasFace)
            {
                FilterFaceFrame(_rawFace, outFace, currentTimeSeconds);
            }

            if (outBody != null && hasBody)
            {
                FilterBodyFrame(_rawBody, outBody, currentTimeSeconds);
            }

            _awayMode.Apply(currentTimeSeconds, hasFace || hasBody, _lastAnyTrackingTime, outFace, outBody);

            if (outFace != null && hasFace) Interpolator.Face(outFace, _rawFace.TimestampSeconds, currentTimeSeconds);
            if (outBody != null && hasBody)
            {
                double stamp = Math.Max(_rawBody.TimestampSeconds,
                    Math.Max(_rawBody.LeftHand.TimestampSeconds, _rawBody.RightHand.TimestampSeconds));
                Interpolator.Body(outBody, stamp, currentTimeSeconds);
            }
        }

        /// <summary>Seconds over which the face blends when the Auto source switches between iPhone and webcam.</summary>
        public const double SourceCrossFadeSeconds = 0.25;
        private readonly UnifiedFaceFrame _lastFace = new UnifiedFaceFrame();
        private readonly UnifiedFaceFrame _fadeFrom = new UnifiedFaceFrame();
        private bool _haveLastFace, _lastWasWebcam;
        private double _fadeStart = -1;

        /// <summary>Which face is in use: "iPhone", "Webcam" or "none".</summary>
        public string ActiveFaceSource { get; private set; } = "none";

        private void CrossFadeFaceSource(double now)
        {
            bool webcam = ActiveMode == TrackingSourceMode.WebcamOnly || IsUsingIPhoneFailover;
            ActiveFaceSource = UsingVmcFace ? "VMC" : webcam ? "Webcam" : "iPhone";
            if (_haveLastFace && webcam != _lastWasWebcam)
            {
                CopyFace(_lastFace, _fadeFrom);
                _fadeStart = now;
            }
            _lastWasWebcam = webcam;
            if (_fadeStart >= 0)
            {
                float t = (float)((now - _fadeStart) / SourceCrossFadeSeconds);
                if (t >= 1f) _fadeStart = -1;
                else BlendFace(_fadeFrom, _rawFace, Mathf.SmoothStep(0f, 1f, t));
            }
            CopyFace(_rawFace, _lastFace);
            _haveLastFace = true;
        }

        /// <summary>Writes from→to at <paramref name="t"/> into <paramref name="to"/>.</summary>
        public static void BlendFace(UnifiedFaceFrame from, UnifiedFaceFrame to, float t)
        {
            for (int i = 0; i < to.Blendshapes.Length; i++) to.Blendshapes[i] = Mathf.Lerp(from.Blendshapes[i], to.Blendshapes[i], t);
            to.HeadRotation = Quaternion.Slerp(from.HeadRotation, to.HeadRotation, t);
            to.HeadPosition = Vector3.Lerp(from.HeadPosition, to.HeadPosition, t);
            to.LeftEyeRotation = Quaternion.Slerp(from.LeftEyeRotation, to.LeftEyeRotation, t);
            to.RightEyeRotation = Quaternion.Slerp(from.RightEyeRotation, to.RightEyeRotation, t);
        }

        private bool ResolveFaceSource(double currentTimeSeconds)
        {
            _rawFace.Clear();
            IsUsingIPhoneFailover = false;
            UsingVmcFace = false;
            if (ActiveMode == TrackingSourceMode.Hybrid && VmcFace != null && VmcFace.TryReadLatestFaceFrame(_rawFace) && _rawFace.IsValid)
            {
                UsingVmcFace = true;
                return true;
            }
            _rawFace.Clear();

            if (ActiveMode == TrackingSourceMode.WebcamOnly)
            {
                return _webcamFace != null && _webcamFace.TryReadLatestFaceFrame(_rawFace);
            }

            bool gotIphone = _iphoneFace != null && _iphoneFace.TryReadLatestFaceFrame(_iphoneFaceScratch) && _iphoneFaceScratch.IsValid;
            if (gotIphone)
            {
                if (Math.Abs(_iphoneFaceScratch.TimestampSeconds - _lastIphoneStampSeen) > 1e-6)
                {
                    _lastIphoneStampSeen = _iphoneFaceScratch.TimestampSeconds;
                    _lastIphonePacketTime = currentTimeSeconds;
                }
            }

            bool iphoneFresh = gotIphone && (currentTimeSeconds - _lastIphonePacketTime) <= IPhoneStaleThresholdSeconds;

            if (ActiveMode == TrackingSourceMode.IPhoneOnly)
            {
                if (gotIphone)
                {
                    CopyFace(_iphoneFaceScratch, _rawFace);
                    return true;
                }
                return false;
            }

            // Hybrid mode: prefer fresh iPhone face; gracefully fall back to webcam face if stale.
            if (iphoneFresh)
            {
                CopyFace(_iphoneFaceScratch, _rawFace);
                return true;
            }

            if (_webcamFace != null && _webcamFace.TryReadLatestFaceFrame(_webcamFaceScratch) && _webcamFaceScratch.IsValid)
            {
                IsUsingIPhoneFailover = true;
                CopyFace(_webcamFaceScratch, _rawFace);
                return true;
            }

            if (gotIphone)
            {
                CopyFace(_iphoneFaceScratch, _rawFace);
                return true;
            }

            return false;
        }

        private double _now;

        /// <summary>Slow breathing for when no camera tracks the body (about 15 breaths a minute).</summary>
        private Quaternion Breath(float degrees) =>
            Quaternion.Euler(Mathf.Sin((float)(_now * 2.0 * Math.PI / 4.0)) * degrees, 0f, 0f);

        private bool ResolveBodySource()
        {
            _rawBody.IsValid = false;
            UsingVmcBody = false;
            if (ActiveMode == TrackingSourceMode.Hybrid && VmcBody != null && VmcBody.TryReadLatestBodyFrame(_rawBody) && _rawBody.IsValid)
            {
                UsingVmcBody = true;
                return true;
            }
            _rawBody.IsValid = false;

            if (ActiveMode == TrackingSourceMode.IPhoneOnly)
            {
                // Derive subtle upper-body sway from head rotation when no webcam body tracker is active.
                if (_rawFace.IsValid)
                {
                    _rawBody.SpineRotation = Quaternion.Slerp(Quaternion.identity, _rawFace.HeadRotation, 0.15f) * Breath(0.6f);
                    _rawBody.ChestRotation = Quaternion.Slerp(Quaternion.identity, _rawFace.HeadRotation, 0.25f) * Breath(1.2f);
                    _rawBody.NeckRotation = Quaternion.Slerp(Quaternion.identity, _rawFace.HeadRotation, 0.4f);
                    _rawBody.HeadRotation = _rawFace.HeadRotation;
                    _rawBody.LeftUpperArmRotation = Quaternion.Euler(0f, 0f, 65f);
                    _rawBody.RightUpperArmRotation = Quaternion.Euler(0f, 0f, -65f);
                    _rawBody.LeftLowerArmRotation = Quaternion.identity;
                    _rawBody.RightLowerArmRotation = Quaternion.identity;
                    _rawBody.IsValid = true;
                    return true;
                }
                return false;
            }

            bool gotBody = _webcamBody != null && _webcamBody.TryReadLatestBodyFrame(_rawBody) && _rawBody.IsValid;
            if (!gotBody && (ActiveMode == TrackingSourceMode.Hybrid || _webcamBody == null) && _rawFace.IsValid)
            {
                // Auto with no body from the webcam (no camera, or out of frame): follow the head and breathe.
                _rawBody.SpineRotation = Quaternion.Slerp(Quaternion.identity, _rawFace.HeadRotation, 0.15f) * Breath(0.6f);
                _rawBody.ChestRotation = Quaternion.Slerp(Quaternion.identity, _rawFace.HeadRotation, 0.25f) * Breath(1.2f);
                _rawBody.NeckRotation = Quaternion.Slerp(Quaternion.identity, _rawFace.HeadRotation, 0.4f);
                _rawBody.HeadRotation = _rawFace.HeadRotation;
                _rawBody.LeftUpperArmRotation = Quaternion.Euler(0f, 0f, 65f);
                _rawBody.RightUpperArmRotation = Quaternion.Euler(0f, 0f, -65f);
                _rawBody.LeftLowerArmRotation = Quaternion.identity;
                _rawBody.RightLowerArmRotation = Quaternion.identity;
                _rawBody.IsValid = true;
                return true;
            }
            return gotBody;
        }

        private void ApplyLipSyncBlend(UnifiedFaceFrame face)
        {
            if (LipSyncMode == LipSyncBlendMode.Disabled || _lipSync == null || !face.IsValid)
            {
                return;
            }

            if (!_lipSync.TryReadVowelWeights(out float a, out float i, out float u, out float e, out float o, out float jawOpen))
            {
                return;
            }

            if (LipSyncMode == LipSyncBlendMode.MaxBlend)
            {
                face.SetWeight(ArkitBlendshape.JawOpen, Mathf.Max(face.GetWeight(ArkitBlendshape.JawOpen), jawOpen));
                face.SetWeight(ArkitBlendshape.MouthFunnel, Mathf.Max(face.GetWeight(ArkitBlendshape.MouthFunnel), o * 0.85f));
                face.SetWeight(ArkitBlendshape.MouthPucker, Mathf.Max(face.GetWeight(ArkitBlendshape.MouthPucker), u * 0.85f));
                face.SetWeight(ArkitBlendshape.MouthSmileLeft, Mathf.Max(face.GetWeight(ArkitBlendshape.MouthSmileLeft), i * 0.45f));
                face.SetWeight(ArkitBlendshape.MouthSmileRight, Mathf.Max(face.GetWeight(ArkitBlendshape.MouthSmileRight), i * 0.45f));
            }
            else if (LipSyncMode == LipSyncBlendMode.VowelBlend)
            {
                ApplyVowelBlend(face, a, i, u, e, o, jawOpen);
            }
            else if (LipSyncMode == LipSyncBlendMode.MicPriority)
            {
                face.SetWeight(ArkitBlendshape.JawOpen, jawOpen);
                face.SetWeight(ArkitBlendshape.MouthFunnel, o * 0.85f);
                face.SetWeight(ArkitBlendshape.MouthPucker, u * 0.85f);
            }
        }

        /// <summary>
        /// Mic picks the vowel, camera decides how open: the shares of A/I/U/E/O shape the mouth (funnel, pucker,
        /// stretch, how much of the opening is jaw) while the camera's jaw (or the mic's, if larger) sets the size.
        /// Silence leaves the camera mouth untouched; the blend grows with how clearly a vowel is heard.
        /// </summary>
        public static void ApplyVowelBlend(UnifiedFaceFrame face, float a, float i, float u, float e, float o, float micJaw)
        {
            float sum = a + i + u + e + o;
            if (sum < 0.05f) return;
            float sA = a / sum, sI = i / sum, sU = u / sum, sE = e / sum, sO = o / sum;
            float confidence = Mathf.Clamp01(sum * 2f);
            float open = Mathf.Max(face.GetWeight(ArkitBlendshape.JawOpen), micJaw * 0.7f);
            float jaw = open * (sA + 0.6f * sE + 0.7f * sO + 0.35f * sI + 0.3f * sU);
            void Mix(ArkitBlendshape s, float mic) => face.SetWeight(s, Mathf.Lerp(face.GetWeight(s), Mathf.Clamp01(mic), confidence));
            Mix(ArkitBlendshape.JawOpen, jaw);
            Mix(ArkitBlendshape.MouthFunnel, sO * 0.8f);
            Mix(ArkitBlendshape.MouthPucker, sU * 0.85f);
            Mix(ArkitBlendshape.MouthStretchLeft, sI * 0.6f + sE * 0.35f);
            Mix(ArkitBlendshape.MouthStretchRight, sI * 0.6f + sE * 0.35f);
        }

        private bool TryMicOnlyFace()
        {
            if (LipSyncMode == LipSyncBlendMode.Disabled || _lipSync == null || !_haveLastFace) return false;
            if (!_lipSync.TryReadVowelWeights(out float a, out float i, out float u, out float e, out float o, out float jaw)) return false;
            if (a + i + u + e + o < 0.05f && jaw < 0.05f) return false;
            CopyFace(_lastFace, _rawFace);
            _rawFace.IsValid = true;
            _rawFace.SetWeight(ArkitBlendshape.JawOpen, jaw);
            return true;
        }

        private void ApplyMotionStyle(UnifiedFaceFrame face, UnifiedUpperBodyFrame body)
        {
            float torsoScale = 1.0f;
            float zScale = 1.0f;

            switch (MotionStyle)
            {
                case MotionStylePreset.Dynamic:
                    torsoScale = 1.25f;
                    zScale = 1.15f;
                    break;
                case MotionStylePreset.Flat:
                    torsoScale = 0.85f;
                    zScale = 0.25f;
                    break;
                case MotionStylePreset.Custom:
                    torsoScale = CustomTorsoMultiplier;
                    zScale = CustomZDepthMultiplier;
                    break;
            }

            if (face != null && face.IsValid)
            {
                face.HeadPosition = new Vector3(face.HeadPosition.x, face.HeadPosition.y, face.HeadPosition.z * zScale);
            }

            if (body != null && body.IsValid)
            {
                body.SpineRotation = ScaleQuaternion(body.SpineRotation, torsoScale);
                body.ChestRotation = ScaleQuaternion(body.ChestRotation, torsoScale);
                body.RootPositionOffset = new Vector3(
                    body.RootPositionOffset.x * torsoScale,
                    body.RootPositionOffset.y * torsoScale,
                    body.RootPositionOffset.z * zScale);
            }
        }

        private void FilterFaceFrame(UnifiedFaceFrame src, UnifiedFaceFrame dst, double ts)
        {
            for (int i = 0; i < (int)ArkitBlendshape.Count; i++)
            {
                dst.Blendshapes[i] = Mathf.Clamp01(_faceFilters[i].Filter(src.Blendshapes[i], ts));
            }

            dst.HeadRotation = _headRotFilter.Filter(src.HeadRotation, ts);
            dst.HeadPosition = _headPosFilter.Filter(src.HeadPosition, ts);
            dst.LeftEyeRotation = _leftEyeFilter.Filter(src.LeftEyeRotation, ts);
            dst.RightEyeRotation = _rightEyeFilter.Filter(src.RightEyeRotation, ts);

            if (UseDeadZone)
            {
                if (!_faceHeld)
                {
                    _faceHeld = true;
                    Array.Copy(dst.Blendshapes, _heldBlendshapes, _heldBlendshapes.Length);
                    _heldHead = dst.HeadRotation;
                    _heldHeadPos = dst.HeadPosition;
                    _heldLeftEye = dst.LeftEyeRotation;
                    _heldRightEye = dst.RightEyeRotation;
                }

                for (int i = 0; i < _heldBlendshapes.Length; i++)
                {
                    _heldBlendshapes[i] = DeadZone.Apply(_heldBlendshapes[i], dst.Blendshapes[i], BlendshapeDeadZone);
                    dst.Blendshapes[i] = Mathf.Clamp01(_heldBlendshapes[i]);
                }
                dst.HeadRotation = _heldHead = DeadZone.Apply(_heldHead, dst.HeadRotation, HeadDeadZoneDegrees);
                dst.HeadPosition = _heldHeadPos = DeadZone.Apply(_heldHeadPos, dst.HeadPosition, HeadPositionDeadZone);
                dst.LeftEyeRotation = _heldLeftEye = DeadZone.Apply(_heldLeftEye, dst.LeftEyeRotation, EyeDeadZoneDegrees);
                dst.RightEyeRotation = _heldRightEye = DeadZone.Apply(_heldRightEye, dst.RightEyeRotation, EyeDeadZoneDegrees);
            }
            dst.TimestampSeconds = ts;
            dst.Confidence = src.Confidence;
            dst.IsValid = true;
        }

        private void FilterBodyFrame(UnifiedUpperBodyFrame src, UnifiedUpperBodyFrame dst, double ts)
        {
            dst.SpineRotation = _spineFilter.Filter(src.SpineRotation, ts);
            dst.ChestRotation = _chestFilter.Filter(src.ChestRotation, ts);
            dst.NeckRotation = _neckFilter.Filter(src.NeckRotation, ts);
            dst.HeadRotation = _bodyHeadFilter.Filter(src.HeadRotation, ts);
            dst.RootPositionOffset = _rootPosFilter.Filter(src.RootPositionOffset, ts);

            // Where the body model can't see an arm but the hand is tracked, use the arm rebuilt from the hand.
            UseHandArm(src, true);
            UseHandArm(src, false);

            // Arms: only follow the pose model while the elbow and wrist are visible; otherwise hold, then ease to rest.
            if (_leftArmPresence.Update(ts, true, src.LeftArmVisibility, src.TimestampSeconds))
            {
                _lShoulderHeld = _lShoulderFilter.Filter(src.LeftShoulderRotation, ts);
                _lUpperHeld = _lUpperArmFilter.Filter(src.LeftUpperArmRotation, ts);
                _lLowerHeld = _lLowerArmFilter.Filter(src.LeftLowerArmRotation, ts);
            }
            float lw = _leftArmPresence.Weight;
            dst.LeftShoulderRotation = Quaternion.Slerp(Quaternion.identity, _lShoulderHeld, lw);
            dst.LeftUpperArmRotation = Quaternion.Slerp(RestLeftUpperArm, _lUpperHeld, lw);
            dst.LeftLowerArmRotation = Quaternion.Slerp(Quaternion.identity, _lLowerHeld, lw);
            dst.LeftArmVisibility = lw;

            if (_rightArmPresence.Update(ts, true, src.RightArmVisibility, src.TimestampSeconds))
            {
                _rShoulderHeld = _rShoulderFilter.Filter(src.RightShoulderRotation, ts);
                _rUpperHeld = _rUpperArmFilter.Filter(src.RightUpperArmRotation, ts);
                _rLowerHeld = _rLowerArmFilter.Filter(src.RightLowerArmRotation, ts);
            }
            float rw = _rightArmPresence.Weight;
            dst.RightShoulderRotation = Quaternion.Slerp(Quaternion.identity, _rShoulderHeld, rw);
            dst.RightUpperArmRotation = Quaternion.Slerp(RestRightUpperArm, _rUpperHeld, rw);
            dst.RightLowerArmRotation = Quaternion.Slerp(Quaternion.identity, _rLowerHeld, rw);
            dst.RightArmVisibility = rw;

            StabilizeHand(src.LeftHand, dst.LeftHand, _lWristFilter, _leftHandFilters, _leftHandPresence, ts);
            StabilizeHand(src.RightHand, dst.RightHand, _rWristFilter, _rightHandFilters, _rightHandPresence, ts);

            dst.TimestampSeconds = ts;
            dst.Confidence = src.Confidence;
            dst.IsValid = true;
        }

        private static void UseHandArm(UnifiedUpperBodyFrame src, bool left)
        {
            HandPoseFrame hand = left ? src.LeftHand : src.RightHand;
            float vis = left ? src.LeftArmVisibility : src.RightArmVisibility;
            if (vis >= 0.5f || !hand.IsTracked || !hand.HasArm) return;
            if (left)
            {
                src.LeftUpperArmRotation = hand.ArmUpper;
                src.LeftLowerArmRotation = hand.ArmLower;
                src.LeftShoulderRotation = Quaternion.identity;
                src.LeftArmVisibility = Mathf.Max(0.6f, hand.Confidence);
            }
            else
            {
                src.RightUpperArmRotation = hand.ArmUpper;
                src.RightLowerArmRotation = hand.ArmLower;
                src.RightShoulderRotation = Quaternion.identity;
                src.RightArmVisibility = Mathf.Max(0.6f, hand.Confidence);
            }
        }

        /// <summary>
        /// A hand shows only after a few confident detections, is smoothed (wrist and all 15 finger joints), is
        /// held briefly when lost, then eases to the rest pose via <see cref="HandPoseFrame.Weight"/>.
        /// </summary>
        private static void StabilizeHand(HandPoseFrame src, HandPoseFrame dst, OneEuroFilterQuaternion wristFilter,
            HandFilterBank bank, TrackStabilizer presence, double now)
        {
            bool take = presence.Update(now, src.IsTracked, src.Confidence, src.TimestampSeconds);
            if (take)
            {
                double t = src.TimestampSeconds > 0 ? src.TimestampSeconds : now;
                dst.WristRotation = wristFilter.Filter(src.WristRotation, t);
                dst.WristPosition = bank.WristPosition.Filter(src.WristPosition, t);
                for (int i = 0; i < dst.FingerRotations.Length; i++)
                {
                    dst.FingerRotations[i] = bank.Fingers[i].Filter(src.FingerRotations[i], t);
                }
                dst.Confidence = src.Confidence;
                dst.TimestampSeconds = src.TimestampSeconds;
            }

            if (!presence.IsActive)
            {
                if (dst.IsTracked)
                {
                    wristFilter.Reset();
                    bank.Reset();
                }
                dst.Reset();
                dst.Weight = 0f;
                return;
            }

            dst.IsTracked = true;
            dst.Weight = presence.Weight;
        }

        private sealed class HandFilterBank
        {
            public readonly OneEuroFilterQuaternion[] Fingers = new OneEuroFilterQuaternion[15];
            public readonly OneEuroFilterVector3 WristPosition = new OneEuroFilterVector3();

            public HandFilterBank()
            {
                for (int i = 0; i < Fingers.Length; i++) Fingers[i] = new OneEuroFilterQuaternion();
            }

            public void ApplyPreset(ResponsivenessPreset preset)
            {
                foreach (OneEuroFilterQuaternion f in Fingers) f.ApplyPreset(preset);
                WristPosition.ApplyPreset(preset);
            }

            public void Reset()
            {
                foreach (OneEuroFilterQuaternion f in Fingers) f.Reset();
                WristPosition.Reset();
            }
        }

        private void ApplyResponsivenessToFilters(ResponsivenessPreset preset)
        {
            for (int i = 0; i < _faceFilters.Length; i++)
            {
                _faceFilters[i].ApplyPreset(preset);
            }

            _headRotFilter.ApplyPreset(preset);
            _headPosFilter.ApplyPreset(preset);
            _leftEyeFilter.ApplyPreset(preset);
            _rightEyeFilter.ApplyPreset(preset);
            _spineFilter.ApplyPreset(preset);
            _chestFilter.ApplyPreset(preset);
            _neckFilter.ApplyPreset(preset);
            _bodyHeadFilter.ApplyPreset(preset);
            _rootPosFilter.ApplyPreset(preset);
            _lShoulderFilter.ApplyPreset(preset);
            _lUpperArmFilter.ApplyPreset(preset);
            _lLowerArmFilter.ApplyPreset(preset);
            _lWristFilter.ApplyPreset(preset);
            _rShoulderFilter.ApplyPreset(preset);
            _rUpperArmFilter.ApplyPreset(preset);
            _rLowerArmFilter.ApplyPreset(preset);
            _rWristFilter.ApplyPreset(preset);
            _leftHandFilters.ApplyPreset(preset);
            _rightHandFilters.ApplyPreset(preset);
        }

        private static Quaternion ScaleQuaternion(Quaternion q, float scale)
        {
            if (Mathf.Approximately(scale, 1f)) return q;
            q.ToAngleAxis(out float angle, out Vector3 axis);
            if (float.IsNaN(angle) || axis.sqrMagnitude < 1e-6f) return Quaternion.identity;
            if (angle > 180f) angle -= 360f;
            return Quaternion.AngleAxis(angle * scale, axis.normalized);
        }

        private static void CopyFace(UnifiedFaceFrame src, UnifiedFaceFrame dst)
        {
            Array.Copy(src.Blendshapes, dst.Blendshapes, src.Blendshapes.Length);
            dst.HeadRotation = src.HeadRotation;
            dst.HeadPosition = src.HeadPosition;
            dst.LeftEyeRotation = src.LeftEyeRotation;
            dst.RightEyeRotation = src.RightEyeRotation;
            dst.TimestampSeconds = src.TimestampSeconds;
            dst.Confidence = src.Confidence;
            dst.IsValid = src.IsValid;
        }
    }
}

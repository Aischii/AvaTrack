using System.Collections.Generic;
using UnityEngine;

namespace VRC.Dynamics
{
    // The real SDK declares the tunables on an abstract base in VRC.Dynamics; the stub mirrors that so the
    // exporter's base-type member walk is exercised.
    public abstract class VRCPhysBoneBase : MonoBehaviour
    {
        public enum LimitType { None, Angle, Hinge, Polar }
        public enum MultiChildType { Ignore, First, Average }

        public Transform rootTransform;
        public List<Transform> ignoreTransforms = new List<Transform>();
        public MultiChildType multiChildType;
        public Vector3 endpointPosition;
        public float pull = 0.2f;
        public float spring = 0.2f;
        public float stiffness;
        public float gravity;
        public float gravityFalloff;
        public float immobile;
        public float radius;
        public LimitType limitType;
        public List<VRCPhysBoneColliderBase> colliders = new List<VRCPhysBoneColliderBase>();
    }

    public abstract class VRCPhysBoneColliderBase : MonoBehaviour
    {
        public enum ShapeType { Sphere, Capsule, Plane }

        public Transform rootTransform;
        public ShapeType shapeType;
        public bool insideBounds;
        public float radius = 0.05f;
        public float height = 0.2f;
        public Vector3 position;
        public Quaternion rotation = Quaternion.identity;
    }
}

namespace VRC.SDK3.Dynamics.PhysBone.Components
{
    public class VRCPhysBone : VRC.Dynamics.VRCPhysBoneBase { }
}

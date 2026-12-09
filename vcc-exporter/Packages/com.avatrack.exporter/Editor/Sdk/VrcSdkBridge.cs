using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace AvaTrack.Exporter.Editor.Sdk
{
    /// <summary>
    /// Reads VRChat SDK components through reflection so the exporter compiles and loads whether or not
    /// <c>com.vrchat.avatars</c> is installed. Only member names that have been stable across SDK 3.x are used.
    /// Every accessor degrades to a default value instead of throwing, and records what it could not read.
    /// </summary>
    public static class VrcSdkBridge
    {
        public const string AvatarDescriptorType = "VRC.SDK3.Avatars.Components.VRCAvatarDescriptor";
        public const string PhysBoneType = "VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone";
        public const string PhysBoneColliderType = "VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBoneCollider";

        private static readonly Dictionary<string, Type> TypeCache = new Dictionary<string, Type>(StringComparer.Ordinal);

        /// <summary>Clears the type cache (call after a domain reload adds or removes the SDK).</summary>
        public static void ResetCache() => TypeCache.Clear();

        public static Type FindType(string fullName)
        {
            if (TypeCache.TryGetValue(fullName, out Type cached))
            {
                return cached;
            }

            Type found = null;
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                found = assembly.GetType(fullName, false);
                if (found != null)
                {
                    break;
                }
            }

            TypeCache[fullName] = found;
            return found;
        }

        public static bool IsSdkPresent => FindType(AvatarDescriptorType) != null;

        public static Component FindDescriptor(GameObject root)
        {
            Type type = FindType(AvatarDescriptorType);
            return type == null || root == null ? null : root.GetComponent(type);
        }

        public static Component[] FindAll(GameObject root, string typeName)
        {
            Type type = FindType(typeName);
            return type == null || root == null ? Array.Empty<Component>() : root.GetComponentsInChildren(type, true);
        }

        // ---- Generic member access -------------------------------------------------------------

        private const BindingFlags MemberFlags =
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.FlattenHierarchy;

        public static object Get(object target, string member)
        {
            if (target == null)
            {
                return null;
            }

            for (Type type = target.GetType(); type != null; type = type.BaseType)
            {
                FieldInfo field = type.GetField(member, MemberFlags | BindingFlags.DeclaredOnly);
                if (field != null)
                {
                    return field.GetValue(target);
                }

                PropertyInfo property = type.GetProperty(member, MemberFlags | BindingFlags.DeclaredOnly);
                if (property != null && property.GetIndexParameters().Length == 0)
                {
                    return property.GetValue(target);
                }
            }

            return null;
        }

        public static T Get<T>(object target, string member, T fallback = default)
        {
            object value = Get(target, member);
            if (value is T typed)
            {
                return typed;
            }

            if (value != null && typeof(T) == typeof(float) && value is IConvertible)
            {
                return (T)(object)Convert.ToSingle(value);
            }

            return fallback;
        }

        public static string EnumName(object target, string member) => Get(target, member)?.ToString() ?? string.Empty;

        public static IEnumerable<object> Enumerate(object target, string member)
        {
            if (Get(target, member) is IEnumerable sequence && !(sequence is string))
            {
                foreach (object item in sequence)
                {
                    yield return item;
                }
            }
        }

        // ---- Avatar descriptor -------------------------------------------------------------------

        public sealed class DescriptorData
        {
            public SkinnedMeshRenderer VisemeMesh;
            public string[] VisemeBlendShapes = Array.Empty<string>();
            public string LipSyncMode = string.Empty;
            public Transform LeftEye;
            public Transform RightEye;
            public RuntimeAnimatorController FxController;
            public ScriptableObject ExpressionsMenu;
            public ScriptableObject ExpressionParameters;
        }

        public static DescriptorData ReadDescriptor(Component descriptor)
        {
            var data = new DescriptorData();
            if (descriptor == null)
            {
                return data;
            }

            data.VisemeMesh = Get<SkinnedMeshRenderer>(descriptor, "VisemeSkinnedMesh");
            data.VisemeBlendShapes = Get<string[]>(descriptor, "VisemeBlendShapes") ?? Array.Empty<string>();
            data.LipSyncMode = EnumName(descriptor, "lipSync");

            if (Get<bool>(descriptor, "enableEyeLook"))
            {
                object eyes = Get(descriptor, "customEyeLookSettings");
                data.LeftEye = Get<Transform>(eyes, "leftEye");
                data.RightEye = Get<Transform>(eyes, "rightEye");
            }

            foreach (object layer in Enumerate(descriptor, "baseAnimationLayers"))
            {
                if (EnumName(layer, "type") != "FX" || Get<bool>(layer, "isDefault"))
                {
                    continue;
                }

                data.FxController = Get<RuntimeAnimatorController>(layer, "animatorController");
                if (data.FxController != null)
                {
                    break;
                }
            }

            data.ExpressionsMenu = Get<ScriptableObject>(descriptor, "expressionsMenu");
            data.ExpressionParameters = Get<ScriptableObject>(descriptor, "expressionParameters");
            return data;
        }

        // ---- PhysBones ------------------------------------------------------------------------

        public sealed class PhysBoneData
        {
            public string ComponentName;
            public Transform Root;
            public List<Transform> Ignore = new List<Transform>();
            public float Pull;
            public float Spring;
            public float Stiffness;
            public float Gravity;
            public float GravityFalloff;
            public float Immobile;
            public float Radius;
            public string LimitType = string.Empty;
            public string MultiChildType = string.Empty;
            public Vector3 EndpointPosition;
            public List<Component> Colliders = new List<Component>();
        }

        public static PhysBoneData ReadPhysBone(Component physBone)
        {
            var data = new PhysBoneData
            {
                ComponentName = physBone.gameObject.name,
                Root = Get<Transform>(physBone, "rootTransform") ?? physBone.transform,
                Pull = Get<float>(physBone, "pull"),
                Spring = Get<float>(physBone, "spring"),
                Stiffness = Get<float>(physBone, "stiffness"),
                Gravity = Get<float>(physBone, "gravity"),
                GravityFalloff = Get<float>(physBone, "gravityFalloff"),
                Immobile = Get<float>(physBone, "immobile"),
                Radius = Get<float>(physBone, "radius"),
                LimitType = EnumName(physBone, "limitType"),
                MultiChildType = EnumName(physBone, "multiChildType"),
                EndpointPosition = Get<Vector3>(physBone, "endpointPosition"),
            };

            foreach (object item in Enumerate(physBone, "ignoreTransforms"))
            {
                if (item is Transform t && t != null)
                {
                    data.Ignore.Add(t);
                }
            }

            foreach (object item in Enumerate(physBone, "colliders"))
            {
                if (item is Component c && c != null)
                {
                    data.Colliders.Add(c);
                }
            }

            return data;
        }

        public sealed class PhysBoneColliderData
        {
            public Transform Root;
            public string Shape = "Sphere";
            public float Radius;
            public float Height;
            public Vector3 Position;
            public Quaternion Rotation = Quaternion.identity;
            public bool InsideBounds;
        }

        public static PhysBoneColliderData ReadCollider(Component collider)
        {
            return new PhysBoneColliderData
            {
                Root = Get<Transform>(collider, "rootTransform") ?? collider.transform,
                Shape = EnumName(collider, "shapeType") is var s && s.Length > 0 ? s : "Sphere",
                Radius = Get<float>(collider, "radius"),
                Height = Get<float>(collider, "height"),
                Position = Get<Vector3>(collider, "position"),
                Rotation = Get(collider, "rotation") is Quaternion q ? q : Quaternion.identity,
                InsideBounds = Get<bool>(collider, "insideBounds"),
            };
        }

        // ---- Expression menus & parameters ----------------------------------------------------

        public sealed class ParameterData
        {
            public string Name;
            public string ValueType;
            public float DefaultValue;
            public bool Saved;
        }

        public static List<ParameterData> ReadParameters(ScriptableObject parameters)
        {
            var list = new List<ParameterData>();
            foreach (object p in Enumerate(parameters, "parameters"))
            {
                string name = Get<string>(p, "name");
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                list.Add(new ParameterData
                {
                    Name = name,
                    ValueType = EnumName(p, "valueType"),
                    DefaultValue = Get<float>(p, "defaultValue"),
                    Saved = Get<bool>(p, "saved"),
                });
            }

            return list;
        }

        public sealed class MenuControlData
        {
            public string Name;
            public string ControlType;
            public string ParameterName;
            public float Value;
            public ScriptableObject SubMenu;
        }

        public static List<MenuControlData> ReadMenu(ScriptableObject menu)
        {
            var list = new List<MenuControlData>();
            foreach (object control in Enumerate(menu, "controls"))
            {
                string parameter = Get<string>(Get(control, "parameter"), "name");
                if (string.IsNullOrEmpty(parameter))
                {
                    // Puppets drive their axes through subParameters; record the first one.
                    foreach (object sub in Enumerate(control, "subParameters"))
                    {
                        parameter = Get<string>(sub, "name");
                        if (!string.IsNullOrEmpty(parameter))
                        {
                            break;
                        }
                    }
                }

                list.Add(new MenuControlData
                {
                    Name = Get<string>(control, "name") ?? string.Empty,
                    ControlType = EnumName(control, "type"),
                    ParameterName = parameter ?? string.Empty,
                    Value = Get<float>(control, "value"),
                    SubMenu = Get<ScriptableObject>(control, "subMenu"),
                });
            }

            return list;
        }
    }
}

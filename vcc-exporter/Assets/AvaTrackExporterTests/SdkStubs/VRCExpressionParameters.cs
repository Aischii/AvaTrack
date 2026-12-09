using System;
using UnityEngine;

namespace VRC.SDK3.Avatars.ScriptableObjects
{
    public class VRCExpressionParameters : ScriptableObject
    {
        public enum ValueType { Int, Float, Bool }

        [Serializable]
        public class Parameter
        {
            public string name;
            public ValueType valueType;
            public float defaultValue;
            public bool saved = true;
            public bool networkSynced = true;
        }

        public Parameter[] parameters;
    }
}

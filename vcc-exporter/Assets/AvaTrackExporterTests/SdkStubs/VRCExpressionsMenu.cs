using System;
using System.Collections.Generic;
using UnityEngine;

namespace VRC.SDK3.Avatars.ScriptableObjects
{
    public class VRCExpressionsMenu : ScriptableObject
    {
        [Serializable]
        public class Control
        {
            public enum ControlType { Button = 101, Toggle = 102, SubMenu = 103, TwoAxisPuppet = 201, FourAxisPuppet = 202, RadialPuppet = 203 }

            [Serializable]
            public class Parameter
            {
                public string name;
            }

            public string name;
            public Texture2D icon;
            public ControlType type;
            public Parameter parameter;
            public float value = 1f;
            public VRCExpressionsMenu subMenu;
            public Parameter[] subParameters;
        }

        public List<Control> controls = new List<Control>();
    }
}

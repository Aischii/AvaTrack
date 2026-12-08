using UnityEngine;

namespace AvaTrack.Avatars
{
    /// <summary>
    /// Implemented by adapters that write ARKit blendshape weights directly onto the mesh, so the
    /// values can be re-applied after any animator or VRM expression pass overwrites them.
    /// </summary>
    internal interface IDirectBlendshapeReapplier
    {
        void ReapplyDirectBlendshapes();
    }

    /// <summary>
    /// Re-applies direct ARKit blendshape weights late in the frame.
    ///
    /// UniVRM's expression merger runs at execution order 11000, and an FX <see cref="Animator"/>
    /// writes blended shapes during the animation pass. Running after both is what keeps tracked
    /// face weights authoritative.
    /// </summary>
    [DefaultExecutionOrder(LateBlendshapeReapplier.ExecutionOrder)]
    public sealed class LateBlendshapeReapplier : MonoBehaviour
    {
        /// <summary>Runs after UniVRM's 11000 and after the animator pass.</summary>
        public const int ExecutionOrder = 12000;

        private IDirectBlendshapeReapplier _target;

        internal void Bind(IDirectBlendshapeReapplier target)
        {
            _target = target;
        }

        private void LateUpdate()
        {
            _target?.ReapplyDirectBlendshapes();
        }
    }
}

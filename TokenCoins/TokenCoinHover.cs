using UnityEngine;

namespace Y4NGZUpgrades.TokenCoins
{
    /// <summary>
    /// Stands a world coin's visual on its edge above the floor, spins it slowly about the vertical and
    /// bobs it gently. It moves only the visual child it sits on, on every machine for that machine's
    /// copy: the networked root and vanilla's falling never move with it, so nothing is synced and each
    /// coin keeps its own phase.
    ///
    /// <para>Until the coin has landed and settled the visual lies flat on the floor, the pose other
    /// mods measure (Matty's Fixes sets an item's floor offset from its renderers just after
    /// <c>Start</c>); then it rises into the hover. The hover height is taken from the Item's floor
    /// offset as it is then, so the coin floats at the same height above the floor whatever offset a
    /// mod set, and the root's grab box and scan node follow it. The pop-up hologram is a copy of the
    /// prefab that is never spawned and whose GrabbableObject vanilla destroys; it lies face up on its root.</para>
    /// </summary>
    internal sealed class TokenCoinHover : MonoBehaviour
    {
        /// <summary>Gap between the floor and the coin's lowest point at the middle of the bob.</summary>
        internal const float HoverGap = 0.3f;

        /// <summary>The bob rises and falls this far from its middle.</summary>
        internal const float BobAmplitude = 0.02f;

        private const float BobSeconds = 2.6f;
        private const float SpinDegreesPerSecond = 60f;
        private const float SettleSeconds = 0.5f;
        private const float RiseSeconds = 0.6f;

        // The mesh's face normal is its local +Y and the top of its face its local +Z; this stands it on
        // its edge with the face toward -Z and the top of the face up.
        private static readonly Quaternion OnEdge = Quaternion.Euler(-90f, 0f, 0f);

        /// <summary>The coin's radius: standing on its edge, its centre is this far above its lowest
        /// point. Serialized so instances keep it.</summary>
        public float Radius;

        private Transform _transform;
        private GrabbableObject _grabbable;
        private BoxCollider _grabBox;
        private Transform _scanNode;
        private Vector3 _restPosition;
        private float _phase;
        private float _centreHeight;
        private float _spawnedAt = -1f;
        private float _riseStartedAt = -1f;
        private bool _risen;

        private void Awake()
        {
            _transform = transform;
            _restPosition = _transform.localPosition;
            _grabbable = GetComponentInParent<GrabbableObject>();
            _grabBox = GetComponentInParent<BoxCollider>();
            ScanNodeProperties scanNode = _grabbable != null ? _grabbable.GetComponentInChildren<ScanNodeProperties>() : null;
            _scanNode = scanNode != null ? scanNode.transform : null;
            _phase = (GetInstanceID() & 0xFF) * 0.37f;
        }

        private void Update()
        {
            if (_riseStartedAt < 0f && !TryStartRise())
                return;

            float t = Time.time + _phase;
            Vector3 position = new Vector3(0f, _centreHeight + BobAmplitude * Mathf.Sin(t * (2f * Mathf.PI / BobSeconds)), 0f);
            Quaternion rotation = Quaternion.AngleAxis(t * SpinDegreesPerSecond, Vector3.up) * OnEdge;
            if (!_risen)
            {
                float k = (Time.time - _riseStartedAt) / RiseSeconds;
                if (k >= 1f)
                {
                    _risen = true;
                }
                else
                {
                    k = Mathf.SmoothStep(0f, 1f, k);
                    position = Vector3.Lerp(_restPosition, position, k);
                    rotation = Quaternion.Slerp(Quaternion.identity, rotation, k);
                }
            }
            _transform.SetLocalPositionAndRotation(position, rotation);
        }

        /// <summary>True once the spawned coin has lain on the floor for <see cref="SettleSeconds"/>;
        /// places the hover, the grab box and the scan node above the floor then.</summary>
        private bool TryStartRise()
        {
            // A hologram has no GrabbableObject once vanilla's deferred Destroy ran, and was never spawned
            // before. Its box centres the copy's root, so the visual goes back onto the root, face up.
            if (_grabbable == null)
            {
                _transform.localPosition = Vector3.zero;
                enabled = false;
                return false;
            }
            if (!_grabbable.IsSpawned)
                return false;
            if (_spawnedAt < 0f)
                _spawnedAt = Time.time;
            if (!_grabbable.reachedFloorTarget || Time.time - _spawnedAt < SettleSeconds)
                return false;

            // The root rests at the floor plus the Item's floor offset, whoever set it.
            _centreHeight = HoverGap + Radius - _grabbable.itemProperties.verticalOffset;
            Vector3 centre = new Vector3(0f, _centreHeight, 0f);
            if (_grabBox != null)
                _grabBox.center = centre;
            if (_scanNode != null)
                _scanNode.localPosition = centre;
            _riseStartedAt = Time.time;
            return true;
        }
    }
}

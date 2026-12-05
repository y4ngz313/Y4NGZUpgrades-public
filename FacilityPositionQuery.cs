using System.Collections.Generic;
using UnityEngine;

namespace Y4NGZUpgrades
{
    /// <summary>
    /// Answers "is this world position inside the facility interior?" with the nearest-AI-node
    /// test: the interior and the surface each carry their own node set
    /// (<c>RoundManager.insideAINodes</c> / <c>outsideAINodes</c>), so whichever set is closer is
    /// the volume the position sits in. A level without interior nodes has no interior.
    ///
    /// Node positions are copied once per level: vanilla builds each node array in one call and
    /// replaces the reference when it regenerates, and nodes never move, so a capture is reused
    /// while both array references are unchanged and the first live node of each array is still alive (a destroyed
    /// level leaves its stale arrays on the manager). Sweeps call <see cref="CaptureNodes"/> and
    /// then <see cref="IsInsideFactoryCaptured"/> per position. The buffers are shared statics:
    /// main thread only, and a capture is valid until the next one.
    /// </summary>
    internal static class FacilityPositionQuery
    {
        private static readonly List<Vector3> InsideNodes = new List<Vector3>();
        private static readonly List<Vector3> OutsideNodes = new List<Vector3>();

        private static bool _captured;
        private static GameObject[] _capturedInsideArray;
        private static GameObject[] _capturedOutsideArray;
        private static GameObject _insideProbe;
        private static GameObject _outsideProbe;

        /// <summary>Single-position form: captures the current nodes and tests one position.</summary>
        internal static bool IsInsideFactory(Vector3 position)
        {
            CaptureNodes();
            return IsInsideFactoryCaptured(position);
        }

        /// <summary>
        /// Makes the inside/outside AI node positions current, copying only when the level's node
        /// arrays changed or their nodes were destroyed. Returns false when there is no interior
        /// node (no RoundManager, or a level such as the Company moon), in which case every
        /// captured test answers false.
        /// </summary>
        internal static bool CaptureNodes()
        {
            RoundManager manager = RoundManager.Instance;
            if (manager == null)
            {
                Reset();
                return false;
            }

            if (!_captured
                || !ReferenceEquals(manager.insideAINodes, _capturedInsideArray)
                || !ReferenceEquals(manager.outsideAINodes, _capturedOutsideArray)
                || IsDestroyed(_insideProbe)
                || IsDestroyed(_outsideProbe))
            {
                InsideNodes.Clear();
                OutsideNodes.Clear();
                _capturedInsideArray = manager.insideAINodes;
                _capturedOutsideArray = manager.outsideAINodes;
                _insideProbe = CopyNodePositions(_capturedInsideArray, InsideNodes);
                _outsideProbe = CopyNodePositions(_capturedOutsideArray, OutsideNodes);
                _captured = true;
            }

            return InsideNodes.Count > 0;
        }

        /// <summary>
        /// <see cref="CaptureNodes"/>, answering whether the level has both an interior and a surface
        /// node: only then does the nearest-node test tell the two sides apart.
        /// </summary>
        internal static bool CaptureNodesOnBothSides()
        {
            return CaptureNodes() && OutsideNodes.Count > 0;
        }

        /// <summary>Tests a position against the last <see cref="CaptureNodes"/> snapshot.</summary>
        internal static bool IsInsideFactoryCaptured(Vector3 position)
        {
            float insideSqr = ClosestSqrDistance(InsideNodes, position);
            if (insideSqr == float.MaxValue)
                return false;

            return insideSqr < ClosestSqrDistance(OutsideNodes, position);
        }

        private static void Reset()
        {
            InsideNodes.Clear();
            OutsideNodes.Clear();
            _captured = false;
            _capturedInsideArray = null;
            _capturedOutsideArray = null;
            _insideProbe = null;
            _outsideProbe = null;
        }

        // A probe never set (no live node at copy time) cannot be destroyed; only a probe that
        // was a live object and now compares equal to null has lost its level.
        private static bool IsDestroyed(GameObject probe)
        {
            return !ReferenceEquals(probe, null) && probe == null;
        }

        /// <summary>Copies every live node position; returns the first live node, the staleness probe.</summary>
        private static GameObject CopyNodePositions(GameObject[] nodes, List<Vector3> into)
        {
            if (nodes == null)
                return null;

            GameObject probe = null;
            for (int i = 0; i < nodes.Length; i++)
            {
                GameObject node = nodes[i];
                if (node == null)
                    continue;

                if (probe == null)
                    probe = node;
                into.Add(node.transform.position);
            }

            return probe;
        }

        private static float ClosestSqrDistance(List<Vector3> nodes, Vector3 position)
        {
            float best = float.MaxValue;
            for (int i = 0; i < nodes.Count; i++)
            {
                float sqr = (nodes[i] - position).sqrMagnitude;
                if (sqr < best)
                    best = sqr;
            }

            return best;
        }
    }
}

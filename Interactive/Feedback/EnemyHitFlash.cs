using UnityEngine;

namespace Y4NGZUpgrades.Interactive.Feedback
{
    /// <summary>
    /// Whole-body hit feedback on a creature: a short click at the body centre. Fired from
    /// <c>CombatFeedbackPatch</c>'s postfix on <c>EnemyAI.HitEnemy</c>, so it covers every damage
    /// source, not just this mod's weapons.
    ///
    /// Anything position- or material-aware belongs in <c>WeaponImpactEffects.PlayCreatureImpact</c>
    /// (BetterArmory) and <c>ImpactMaterialCatalog</c>, which draw at the exact hit point.
    /// </summary>
    internal static class EnemyHitFlash
    {
        private static AudioClip _impactClip;

        public static void Pulse(EnemyAI enemy)
        {
            if (enemy == null) return;

            PlayImpactSound(enemy);
        }

        private static void PlayImpactSound(EnemyAI enemy)
        {
            AudioClip clip = GetImpactClip();
            if (clip == null) return;
            AudioSource.PlayClipAtPoint(clip, ResolveCenter(enemy), 0.16f);
        }

        private static Vector3 ResolveCenter(EnemyAI enemy)
        {
            if (enemy == null) return Vector3.zero;

            if (enemy.eye != null)
                return enemy.eye.position;

            Renderer renderer = null;
            if (enemy.skinnedMeshRenderers != null)
            {
                for (int i = 0; i < enemy.skinnedMeshRenderers.Length; i++)
                {
                    if (enemy.skinnedMeshRenderers[i] != null)
                    {
                        renderer = enemy.skinnedMeshRenderers[i];
                        break;
                    }
                }
            }

            if (renderer == null && enemy.meshRenderers != null)
            {
                for (int i = 0; i < enemy.meshRenderers.Length; i++)
                {
                    if (enemy.meshRenderers[i] != null)
                    {
                        renderer = enemy.meshRenderers[i];
                        break;
                    }
                }
            }

            if (renderer != null)
                return renderer.bounds.center;

            return enemy.transform.position + Vector3.up;
        }

        private static AudioClip GetImpactClip()
        {
            if (_impactClip != null) return _impactClip;

            const int sampleRate = 44100;
            const float duration = 0.045f;
            int sampleCount = Mathf.CeilToInt(sampleRate * duration);
            float[] data = new float[sampleCount];

            for (int i = 0; i < sampleCount; i++)
            {
                float t = (float)i / sampleRate;
                float envelope = Mathf.Exp(-t * 70f);
                float click = Mathf.Sin(2f * Mathf.PI * 620f * t) * 0.55f;
                float grit = Mathf.Sin(2f * Mathf.PI * 1510f * t) * 0.25f;
                data[i] = (click + grit) * envelope * 0.38f;
            }

            _impactClip = AudioClip.Create("Y4NGZ_EnemyImpactTick", sampleCount, 1, sampleRate, false);
            _impactClip.SetData(data, 0);
            _impactClip.hideFlags = HideFlags.HideAndDontSave;
            return _impactClip;
        }
    }
}

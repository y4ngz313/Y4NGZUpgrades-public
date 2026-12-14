using System;
using System.Reflection;
using UnityEngine;

namespace Y4NGZUpgrades.UITheme
{
    /// <summary>Reads the neutral Core contract without requiring Core or Y4NGZUI to be installed.</summary>
    internal sealed class OptionalPlayerMenuSizing
    {
        internal const string ContractName = "Y4NGZCompany.Experience.UITheme.PlayerMenuSizing, Y4NGZCore";
        internal const float NormalFactor = 0.7149f;
        internal static readonly OptionalPlayerMenuSizing Instance = new OptionalPlayerMenuSizing(
            name => Type.GetType(name, false), message => OptionalHudSurfaces.Warn?.Invoke(message));

        private readonly OptionalTypeResolver _resolver;
        private readonly Action<string> _warn;
        private Func<float> _factor;
        private Action<Transform> _applyWidth;
        private bool _bound;
        private bool _warned;

        internal OptionalPlayerMenuSizing(Func<string, Type> resolve, Action<string> warn)
        {
            _resolver = new OptionalTypeResolver(new[] { ContractName }, resolve);
            _warn = warn;
        }

        internal float Factor
        {
            get
            {
                Bind();
                try { return _factor != null ? _factor() : NormalFactor; }
                catch (Exception ex) { Warn(ex); return NormalFactor; }
            }
        }

        internal void ApplyWidth(Transform panel)
        {
            Bind();
            try { _applyWidth?.Invoke(panel); }
            catch (Exception ex) { Warn(ex); }
        }

        internal void Reset()
        {
            _factor = null;
            _applyWidth = null;
            _bound = _warned = false;
            _resolver.Reset();
        }

        private void Bind()
        {
            if (_bound) return;
            _bound = true;
            try
            {
                Type type = _resolver.Resolve();
                if (type == null) return;
                _factor = (Func<float>)Delegate.CreateDelegate(typeof(Func<float>), type.GetProperty("Factor").GetGetMethod());
                _applyWidth = (Action<Transform>)Delegate.CreateDelegate(typeof(Action<Transform>),
                    type.GetMethod("ApplyPanelWidth", BindingFlags.Public | BindingFlags.Static));
            }
            catch (Exception ex) { Warn(ex); }
        }

        private void Warn(Exception ex)
        {
            if (_warned) return;
            _warned = true;
            _warn?.Invoke("[PlayerMenu] Core menu sizing could not be read: " + ex.GetType().Name + ": " + ex.Message);
        }
    }
}

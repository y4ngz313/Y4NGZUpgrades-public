using System;
using System.Reflection;
using GameNetcodeStuff;
using UnityEngine;
using BridgeLog = Y4NGZUpgrades.UITheme.OptionalBridgeLog;

namespace Y4NGZUpgrades.Interactive.Feedback
{
    /// <summary>
    /// Gameplay-owned feed into Y4NGZUI's danger renderers. Upgrades keeps damage-source
    /// classification; every presentation call is name-only and becomes a no-op without Y4NGZUI.
    /// </summary>
    internal static class OptionalDangerHudBridge
    {
        private const string PlayerDangerTypeName = "Y4NGZUI.PlayerDangerHud, Y4NGZUI";
        private const string DirectionalDamageTypeName = "Y4NGZUI.DirectionalDamageHud, Y4NGZUI";

        private static Type _playerDangerType;
        private static Type _directionalDamageType;
        private static MethodInfo _updatePlayerState;
        private static MethodInfo _pulseDamage;
        private static MethodInfo _destroyPlayerDanger;
        private static MethodInfo _setPlayerDangerVisible;
        private static MethodInfo _showDirectionalDamage;
        private static MethodInfo _destroyDirectionalDamage;
        private static MethodInfo _setDirectionalDamageVisible;

        internal static void UpdatePlayerState(PlayerControllerB player)
        {
            Resolve();
            Invoke(_updatePlayerState, player);
        }

        internal static void PulseDamage(int damageNumber)
        {
            Resolve();
            Invoke(_pulseDamage, damageNumber);
        }

        internal static void ShowDirectionalDamage(
            PlayerControllerB player,
            Vector3 sourcePosition,
            int damageNumber)
        {
            Resolve();
            Invoke(_showDirectionalDamage, player, sourcePosition, damageNumber);
        }

        internal static void SetPresentationVisible(bool visible)
        {
            Resolve();
            Invoke(_setPlayerDangerVisible, visible);
            Invoke(_setDirectionalDamageVisible, visible);
        }

        internal static void DestroyInstances()
        {
            Resolve();
            Invoke(_destroyDirectionalDamage);
            Invoke(_destroyPlayerDanger);
        }

        internal static void Shutdown()
        {
            DestroyInstances();
            _playerDangerType = null;
            _directionalDamageType = null;
            _updatePlayerState = null;
            _pulseDamage = null;
            _destroyPlayerDanger = null;
            _setPlayerDangerVisible = null;
            _showDirectionalDamage = null;
            _destroyDirectionalDamage = null;
            _setDirectionalDamageVisible = null;
        }

        private static void Resolve()
        {
            if ((_playerDangerType != null && _directionalDamageType != null)
                || !OptionalPluginCapabilities.Y4NGZUi)
            {
                return;
            }

            _playerDangerType = Type.GetType(PlayerDangerTypeName, throwOnError: false);
            _directionalDamageType = Type.GetType(DirectionalDamageTypeName, throwOnError: false);
            _updatePlayerState = Member(_playerDangerType, "PlayerDangerHud", "UpdatePlayerState", internalByDesign: true);
            _pulseDamage = Member(_playerDangerType, "PlayerDangerHud", "PulseDamage", internalByDesign: true);
            _destroyPlayerDanger = Member(_playerDangerType, "PlayerDangerHud", "DestroyInstance");
            _setPlayerDangerVisible = Member(_playerDangerType, "PlayerDangerHud", "SetPresentationVisible");
            _showDirectionalDamage = Member(_directionalDamageType, "DirectionalDamageHud", "ShowFromWorldPosition", internalByDesign: true);
            _destroyDirectionalDamage = Member(_directionalDamageType, "DirectionalDamageHud", "DestroyInstance");
            _setDirectionalDamageVisible = Member(_directionalDamageType, "DirectionalDamageHud", "SetPresentationVisible");
        }

        // Y4NGZUI keeps UpdatePlayerState, PulseDamage and ShowFromWorldPosition internal on purpose, so
        // this name-only Public|Static lookup stays null for them; that is not a changed shape.
        private static MethodInfo Member(Type type, string typeName, string name, bool internalByDesign = false)
        {
            const string effect = "that danger HUD call is skipped";
            if (type == null)
            {
                BridgeLog.Missing("Y4NGZUI", typeName, effect);
                return null;
            }

            MethodInfo method = type.GetMethod(name, BindingFlags.Static | BindingFlags.Public);
            if (method == null && !internalByDesign)
                BridgeLog.Missing("Y4NGZUI", typeName + "." + name, effect);
            return method;
        }

        private static void Invoke(MethodInfo method, params object[] arguments)
        {
            if (method == null)
                return;
            try { method.Invoke(null, arguments); }
            catch (Exception ex) { BridgeLog.Failed("Y4NGZUI " + method.DeclaringType.Name + "." + method.Name, "that danger HUD call is skipped", ex); }
        }
    }
}

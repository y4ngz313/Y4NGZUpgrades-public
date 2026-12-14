using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using BepInEx;
using BepInEx.Configuration;

namespace Y4NGZUpgrades.Config
{
    /// <summary>
    /// Owns the single Gale-visible Y4NGZUpgrades.cfg file: binds every setting into its group,
    /// carries a setting whose group moved or whose key prefix was renamed, runs the one-time
    /// default migrations, and prunes every section that is not a live group.
    /// </summary>
    internal static class Y4NGZConfigFiles
    {
        private static readonly Dictionary<string, Y4NGZConfigScope> Scopes =
            new Dictionary<string, Y4NGZConfigScope>(StringComparer.OrdinalIgnoreCase);
        private static readonly List<ConfigFile> Files = new List<ConfigFile>(1);

        private static ConfigFile _unifiedRoot;
        private static LegacyConfigDocument _unifiedDocument;
        private static bool _initialized;
        private static bool _completed;

        // Moved-group migration. Old copies are retired in one batch behind one backup.
        private static readonly List<ConfigEntryBase> PendingGroupRetirements = new List<ConfigEntryBase>();
        private static readonly HashSet<string> BackedUpBeforeRetiring =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static int _movedValues;

        private const string RetiredSlideRestoreSection = "Animation Restore";
        private static readonly string[] RetiredSlideRestoreKeys =
        {
            "State Mode",
            "Post-Restore Diagnostics",
            "Camera Baseline",
            "Restore Camera Rotation",
            "Restore Visor Pose"
        };

        private const string LegacyOrbitNameTagsKey = "HUD - Show Orbit Name Tags";

        // XP Sources keys of the cut Defuse contract, as the group writes them.
        private static readonly string[] RetiredDefuseKeys =
        {
            "Defuse Correct Wire - Enabled",
            "Defuse Correct Wire - XP Per Wire",
            "Defuse Correct Code - Enabled",
            "Defuse Correct Code - XP",
            "Contract Completion Multipliers - Defuse"
        };

        // XP Sources default migration. The stamp is read once at startup; the pass runs while
        // SaveOnConfigSet is off, so CompleteMigration's save persists it in one batch and stamps
        // the profile afterwards.
        private static int _xpSourceDefaultsStamp;
        private static bool _xpSourceDefaultsPassRan;

        // LGU Upgrade Layout default migration. Same shape: the marker is read once at startup,
        // the bound value changes in memory, and CompleteMigration stamps after its save.
        private static bool _lguClassTreesDefaultStamped;
        private static bool _lguClassTreesDefaultPassRan;
        private static bool _lguClassTreesDefaultStampPending;

        // Re-tier price default migration. Same shape: the stamp is read once at startup, each
        // re-tiered row's existing price keys are judged on the row's first resolution this boot,
        // and CompleteMigration stamps after its save once every row has been judged.
        private static int _upgradePriceDefaultsStamp;
        private static readonly HashSet<string> UpgradePriceDefaultsJudged =
            new HashSet<string>(StringComparer.Ordinal);

        internal static Y4NGZConfigScope PlayerMenu { get; private set; }
        internal static Y4NGZConfigScope Progression { get; private set; }
        internal static Y4NGZConfigScope XpSources { get; private set; }
        internal static Y4NGZConfigScope Fire { get; private set; }

        /// <summary>
        /// The Late Game Upgrades group. A switch that lived elsewhere before binds through
        /// <see cref="Y4NGZConfigScope.MovedFrom"/>.
        /// </summary>
        internal static Y4NGZConfigScope Lgu { get; private set; }

        internal static string UnifiedConfigPath =>
            Path.Combine(Paths.ConfigPath, Y4NGZConfigLayout.UnifiedFileName);
        internal static string ConfigDirectoryPath =>
            Path.Combine(Paths.ConfigPath, Y4NGZConfigLayout.SupportDirectoryName);

        internal static IReadOnlyCollection<ConfigFile> All => Files;

        internal static void Initialize(BepInPlugin ownerMetadata)
        {
            if (_initialized)
                return;

            _initialized = true;
            Directory.CreateDirectory(ConfigDirectoryPath);

            _unifiedDocument = LegacyConfigDocument.Load(UnifiedConfigPath);
            _xpSourceDefaultsStamp = Y4NGZConfigMigration.ReadXpSourceDefaultsStamp(
                ConfigDirectoryPath,
                exception => WarnStampUnreadable(
                    XpSourceDefaultsMigration.MarkerFileName,
                    "the XP source default pass (values equal to an old shipped default change)",
                    exception));
            _lguClassTreesDefaultStamped = Y4NGZConfigMigration.HasLguClassTreesDefaultMarker(ConfigDirectoryPath);
            _upgradePriceDefaultsStamp = ReadUpgradePriceDefaultsStamp(ConfigDirectoryPath);
            _unifiedRoot = new ConfigFile(UnifiedConfigPath, saveOnInit: false, ownerMetadata)
            {
                SaveOnConfigSet = false
            };
            Files.Add(_unifiedRoot);

            PlayerMenu = OpenScope(Y4NGZConfigLayout.PlayerMenuScopeName, string.Empty);
            Progression = OpenScope(Y4NGZConfigLayout.ProgressionScopeName, string.Empty);
            XpSources = OpenScope(Y4NGZConfigLayout.XpSourcesScopeName, string.Empty);
            Lgu = OpenScope(Y4NGZConfigLayout.LguScopeName, string.Empty);
            Fire = OpenScope(Y4NGZConfigLayout.FireScopeName, string.Empty);
        }

        internal static Y4NGZConfigScope Upgrade(UpgradeCatalogTable.Entry entry)
        {
            if (entry == null)
                throw new ArgumentNullException(nameof(entry));
            EnsureInitialized();
            // Rows whose display name changed keep reading the keys a released file holds under
            // the earlier name, which is their grouped key prefix; without it those customised
            // values would be orphaned.
            //
            // Otherwise the identity is the row's immutable ConfigName, never its visible title.
            // The title is conditional (a native family can sell a unique-only variant under a
            // different name) and the imported rows' titles have no "LGU " prefix, which would
            // otherwise collide native and imported Quick Hands and Deeper Pockets on one key.
            string previousName =
                entry.Id == "adrenaline_rush" ? "Adrenaline Rush" :
                entry.Id == "veteran" ? "Veteran" :
                entry.ConfigName;
            return OpenScope(Y4NGZConfigLayout.UpgradeGroupName(entry), entry.ConfigName, previousName);
        }

        internal static Y4NGZConfigScope Upgrade(string stableId)
        {
            return Upgrade(UpgradeCatalogTable.Get(stableId));
        }

        internal static ConfigEntry<T> BindMigrated<T>(
            Y4NGZConfigScope target,
            string section,
            string key,
            T defaultValue,
            string description)
        {
            return BindMigrated(
                target,
                section,
                key,
                defaultValue,
                new ConfigDescription(description));
        }

        internal static ConfigEntry<T> BindMigrated<T>(
            Y4NGZConfigScope target,
            string section,
            string key,
            T defaultValue,
            ConfigDescription description)
        {
            EnsureInitialized();
            if (target == null)
                throw new ArgumentNullException(nameof(target));

            string targetSection = target.GroupName;
            string targetKey = target.Key(section, key);
            // A later catalog pass re-binds every row. Hand back the live entry untouched: the
            // document is a boot-time snapshot, and re-running a migration from it would
            // overwrite whatever the player has changed since.
            if (_unifiedRoot.ContainsKey(new ConfigDefinition(targetSection, targetKey)))
                return _unifiedRoot.Bind(targetSection, targetKey, defaultValue, description);

            bool groupedAlreadyDefines = _unifiedDocument.Contains(targetSection, targetKey);
            ConfigEntry<T> entry = _unifiedRoot.Bind(
                targetSection,
                targetKey,
                defaultValue,
                description);
            if (target.HasPreviousGroup)
            {
                bool moved = TryMoveGroupCopies(target, section, key, defaultValue, description, entry);
                if (_completed)
                    FinishMovedGroupMigration();
                if (moved)
                    return entry;
            }

            if (groupedAlreadyDefines)
                return entry;

            if (target.PreviousKeyPrefix != target.KeyPrefix && Y4NGZConfigMigration.TryGetRenamedGroupValue(
                    _unifiedDocument, targetSection, targetKey, target.PreviousKey(section, key), out T renamed))
            {
                entry.Value = renamed;
            }

            return entry;
        }

        /// <summary>
        /// A key whose group moved keeps its name. The older copy is adopted and queued for
        /// retirement whether or not it supplies the value, so no orphan outlives the move; nothing
        /// else in the older group is touched. The newest copy wins: see
        /// <see cref="Y4NGZConfigScope.ResolveGroupMove{T}"/>.
        /// </summary>
        private static bool TryMoveGroupCopies<T>(
            Y4NGZConfigScope target,
            string section,
            string key,
            T defaultValue,
            ConfigDescription description,
            ConfigEntry<T> entry)
        {
            Y4NGZGroupMove move = target.ResolveGroupMove(
                _unifiedDocument, section, key, defaultValue, out T value);
            if (move.RetiresPreviousCopy)
                AdoptRetiringCopy(target.PreviousGroupName, target.PreviousKey(section, key), defaultValue, description);
            if (!move.Carries)
                return false;

            entry.Value = value;
            _movedValues++;
            return true;
        }

        /// <summary>Binds an older copy so the retirement batch can remove it, unless it is live.</summary>
        private static void AdoptRetiringCopy<T>(string group, string key, T defaultValue, ConfigDescription description)
        {
            if (_unifiedRoot.ContainsKey(new ConfigDefinition(group, key)))
                return;
            PendingGroupRetirements.Add(_unifiedRoot.Bind(group, key, defaultValue, description));
        }

        /// <summary>Retires the moved keys' old copies in one batch behind one backup.</summary>
        private static void RetireMovedGroupKeys()
        {
            if (PendingGroupRetirements.Count > 0)
            {
                ConfigEntryBase[] retiring = PendingGroupRetirements.ToArray();
                PendingGroupRetirements.Clear();
                RetireBindings("lgu-group", "old copies of setting(s) that moved into the LGU group", retiring);
            }

            if (_movedValues > 0)
            {
                Plugin.Log?.LogInfo(
                    $"[Config] Carried {_movedValues} setting(s) unchanged from their earlier groups into "
                    + $"[{Y4NGZConfigLayout.LguScopeName}].");
                _movedValues = 0;
            }
        }

        /// <summary>
        /// Retires the Escape Artist animation-restore keys a released file still holds. Only keys
        /// the file holds are adopted, so a clean file binds and backs up nothing.
        /// </summary>
        private static void RetireSlideRestoreKeys()
        {
            Y4NGZConfigScope scope = Upgrade("panic_slide");
            var held = new List<ConfigEntryBase>();
            foreach (string key in RetiredSlideRestoreKeys)
            {
                if (_unifiedDocument.Contains(scope.GroupName, scope.Key(RetiredSlideRestoreSection, key)))
                    held.Add(BindMigrated(scope, RetiredSlideRestoreSection, key, string.Empty, string.Empty));
            }

            RetireBindings("slide-restore", "Escape Artist animation-restore setting(s)", held.ToArray());
        }

        /// <summary>Retires the cut Defuse contract's XP Sources keys a released file still holds.</summary>
        private static void RetireDefuseKeys()
        {
            var held = new List<ConfigEntryBase>();
            foreach (string key in RetiredDefuseKeys)
            {
                if (_unifiedDocument.Contains(XpSources.GroupName, key))
                    held.Add(_unifiedRoot.Bind(XpSources.GroupName, key, string.Empty, string.Empty));
            }

            RetireBindings("defuse", "Defuse contract XP setting(s)", held.ToArray());
        }

        /// <summary>
        /// Carries a legacy boolean <c>[Progression] HUD - Show Orbit Name Tags</c> value onto the
        /// 3-mode <c>HUD - Player Name Tags</c> entry when the 3-mode key is not yet in the file.
        /// </summary>
        internal static void MigrateLegacyOrbitNameTags(ConfigEntry<PlayerNameTagMode> target)
        {
            EnsureInitialized();
            if (target == null)
                return;

            if (_unifiedDocument.Contains(target.Definition.Section, target.Definition.Key))
                return;

            if (_unifiedDocument.TryGet(Progression.GroupName, LegacyOrbitNameTagsKey, out bool legacyShowOrbit))
            {
                PlayerNameTagMode migrated = PlayerNameTagRules.MigrateLegacyBool(legacyShowOrbit);
                target.Value = migrated;
                Plugin.Log?.LogInfo(
                    $"[Config] Migrated [{Progression.GroupName}] {LegacyOrbitNameTagsKey} ({legacyShowOrbit}) -> "
                    + $"{target.Definition.Key} = {migrated}.");
            }
        }

        /// <summary>Retires the legacy boolean <c>HUD - Show Orbit Name Tags</c> key once migrated.</summary>
        private static void RetireLegacyOrbitNameTagsKey()
        {
            if (!_unifiedDocument.Contains(Progression.GroupName, LegacyOrbitNameTagsKey))
                return;

            ConfigEntryBase held = _unifiedRoot.Bind(Progression.GroupName, LegacyOrbitNameTagsKey, string.Empty, string.Empty);
            RetireBindings("orbit-name-tags", "legacy Show Orbit Name Tags setting", held);
        }

        /// <summary>
        /// Replaces XP Sources values that still hold a default the code has moved, once per
        /// profile. Called after the XP source bindings exist. Only in-memory values change here;
        /// <see cref="CompleteMigration"/> saves them in one batch and then stamps the profile.
        /// Adding a key is a row in <see cref="XpSourceDefaultsMigration"/>, never a change here.
        /// </summary>
        internal static void MigrateXpSourceDefaults()
        {
            EnsureInitialized();
            if (_xpSourceDefaultsPassRan || !XpSourceDefaultsMigration.IsStale(_xpSourceDefaultsStamp))
                return;

            _xpSourceDefaultsPassRan = true;
            IReadOnlyList<XpSourceDefaultsMigration.Row> rows = XpSourceDefaultsMigration.All;
            for (int index = 0; index < rows.Count; index++)
            {
                XpSourceDefaultsMigration.Row row = rows[index];
                var definition = new ConfigDefinition(
                    XpSources.GroupName,
                    XpSources.Key(row.Section, row.Key));
                if (!_unifiedRoot.ContainsKey(definition))
                    continue;

                // TryGetEntry<T> casts instead of type-testing, so asking for the wrong T throws
                // (an int XP amount asked for as float killed Plugin.Awake). Switch on the entry's
                // bound type; a row may move a fraction or an integer XP amount.
                switch (_unifiedRoot[definition])
                {
                    case ConfigEntry<float> floatEntry
                        when XpSourceDefaultsMigration.TryMigrate(
                            row, _xpSourceDefaultsStamp, floatEntry.Value, out double migratedFloat):
                        LogXpSourceMigration(definition, floatEntry.Value, migratedFloat);
                        floatEntry.Value = (float)migratedFloat;
                        break;
                    case ConfigEntry<int> intEntry
                        when XpSourceDefaultsMigration.TryMigrate(
                            row, _xpSourceDefaultsStamp, intEntry.Value, out double migratedInt):
                        LogXpSourceMigration(definition, intEntry.Value, migratedInt);
                        intEntry.Value = (int)Math.Round(migratedInt);
                        break;
                }
            }
        }

        private static void LogXpSourceMigration(ConfigDefinition definition, double oldValue, double newValue)
        {
            Plugin.Log?.LogInfo(
                $"[Config] Migrated XP source [{definition.Section}] {definition.Key}: "
                + $"{oldValue.ToString(CultureInfo.InvariantCulture)} -> "
                + $"{newValue.ToString(CultureInfo.InvariantCulture)} (its default changed since "
                + "this profile was written).");
        }

        /// <summary>
        /// After the save that holds the migrated XP Sources values, the pass has run its once:
        /// the versioned sidecar stamp keeps the next boot from judging those keys again.
        /// </summary>
        private static void MarkXpSourceDefaults()
        {
            if (!_xpSourceDefaultsPassRan)
                return;
            try
            {
                int stamp = XpSourceDefaultsMigration.NextStamp(_xpSourceDefaultsStamp);
                Y4NGZConfigMigration.WriteXpSourceDefaultsStamp(ConfigDirectoryPath, stamp);
                _xpSourceDefaultsStamp = stamp;
                _xpSourceDefaultsPassRan = false;
            }
            catch (Exception exception)
            {
                Plugin.Log?.LogWarning(
                    $"[Config] XP source defaults were migrated, but the one-time stamp could not be written: {exception.Message}");
            }
        }

        /// <summary>
        /// Moves SeparateCatalog profiles to ClassTrees once per profile.
        /// Called straight after the binding, before anything reads it, so a value carried from an
        /// older group is judged the same way. Only the in-memory value changes here;
        /// <see cref="CompleteMigration"/> saves it and then stamps the profile.
        /// </summary>
        internal static void MigrateLguClassTreesDefault(ConfigEntry<Gui.LguUpgradeLayout> layout)
        {
            EnsureInitialized();
            if (layout == null || _lguClassTreesDefaultPassRan)
                return;

            _lguClassTreesDefaultPassRan = true;
            LguClassTreesDefaultMigration.Outcome outcome =
                LguClassTreesDefaultMigration.Decide(_lguClassTreesDefaultStamped, layout.Value);
            if (outcome.Changed)
            {
                Plugin.Log?.LogInfo(
                    $"[Config] Migrated [{layout.Definition.Section}] {layout.Definition.Key}: {layout.Value} -> "
                    + $"{outcome.Layout} (its default changed since this profile was written).");
                layout.Value = outcome.Layout;
            }

            _lguClassTreesDefaultStampPending = outcome.Stamps;
            if (_completed)
                MarkLguClassTreesDefault();
        }

        /// <summary>After the save that holds the migrated layout, the pass has run its once.</summary>
        private static void MarkLguClassTreesDefault()
        {
            if (!_lguClassTreesDefaultStampPending)
                return;
            try
            {
                Y4NGZConfigMigration.WriteLguClassTreesDefaultMarker(ConfigDirectoryPath);
                _lguClassTreesDefaultStamped = true;
                _lguClassTreesDefaultStampPending = false;
            }
            catch (Exception exception)
            {
                Plugin.Log?.LogWarning(
                    $"[Config] The LGU Upgrade Layout default was migrated, but the one-time stamp could not be written: {exception.Message}");
            }
        }

        /// <summary>
        /// The stamp a row's existing price keys are judged against (#701): the profile's own
        /// stamp the first time the row resolves this boot, and the current version on every later
        /// catalog pass, so a value the player changed since is never judged a second time.
        /// </summary>
        internal static int UpgradePriceDefaultsStampFor(string rowId)
        {
            EnsureInitialized();
            return !string.IsNullOrEmpty(rowId) && UpgradePriceDefaultsJudged.Add(rowId)
                ? _upgradePriceDefaultsStamp
                : UpgradePriceDefaultsMigration.CurrentSchemaVersion;
        }

        /// <summary>
        /// After the save that holds the migrated prices, the pass has run its once - but only if
        /// every re-tiered row was judged this boot; otherwise the next boot judges them again.
        /// </summary>
        private static void MarkUpgradePriceDefaults()
        {
            if (!UpgradePriceDefaultsMigration.IsStale(_upgradePriceDefaultsStamp)
                || !UpgradePriceDefaultsMigration.AllJudged(UpgradePriceDefaultsJudged.Contains))
            {
                return;
            }

            try
            {
                int stamp = UpgradePriceDefaultsMigration.NextStamp(_upgradePriceDefaultsStamp);
                Directory.CreateDirectory(ConfigDirectoryPath);
                File.WriteAllText(
                    Path.Combine(ConfigDirectoryPath, UpgradePriceDefaultsMigration.MarkerFileName),
                    UpgradePriceDefaultsMigration.FormatStamp(stamp));
                _upgradePriceDefaultsStamp = stamp;
            }
            catch (Exception exception)
            {
                Plugin.Log?.LogWarning(
                    $"[Config] Re-tiered upgrade prices were migrated, but the one-time stamp could not be written: {exception.Message}");
            }
        }

        /// <summary>
        /// The re-tier price stamp beside the config. An unreadable or absent marker reads as the
        /// legacy stamp, so the worst a damaged file costs is one more pass.
        /// </summary>
        private static int ReadUpgradePriceDefaultsStamp(string supportDirectory)
        {
            try
            {
                string path = Path.Combine(supportDirectory, UpgradePriceDefaultsMigration.MarkerFileName);
                return File.Exists(path)
                    ? UpgradePriceDefaultsMigration.ParseStamp(File.ReadAllText(path))
                    : UpgradePriceDefaultsMigration.LegacySchemaVersion;
            }
            catch (Exception exception)
            {
                WarnStampUnreadable(
                    UpgradePriceDefaultsMigration.MarkerFileName,
                    "the re-tier price pass (prices equal to the old tier's default change)",
                    exception);
                return UpgradePriceDefaultsMigration.LegacySchemaVersion;
            }
        }

        private static void WarnStampUnreadable(string markerFileName, string passWhichRuns, Exception exception)
        {
            Plugin.Log?.LogWarning(
                $"[Y4NGZUpgrades.Config] Could not read '{Path.Combine(ConfigDirectoryPath, markerFileName)}' "
                + $"({exception.GetType().Name}: {exception.Message}); treated as the legacy stamp, so {passWhichRuns} runs again this boot; check the file's permissions.");
            Plugin.Log?.LogDebug(exception.ToString());
        }

        /// <summary>The moved-group tail for a row bound after <see cref="CompleteMigration"/>.</summary>
        private static void FinishMovedGroupMigration()
        {
            if (PendingGroupRetirements.Count == 0)
                return;
            RetireMovedGroupKeys();
            _unifiedRoot.Save();
        }

        /// <summary>
        /// True when the grouped file read at startup already holds this key, under its live or
        /// its earlier key prefix.
        /// </summary>
        internal static bool TargetAlreadyDefines(
            Y4NGZConfigScope target,
            string section,
            string key)
        {
            EnsureInitialized();
            return target != null
                   && (_unifiedDocument.Contains(target.GroupName, target.Key(section, key))
                       || _unifiedDocument.Contains(target.GroupName, target.PreviousKey(section, key)));
        }

        /// <summary>
        /// Adopts then removes obsolete keys so the next save drops them. The file is backed up
        /// first, once per <paramref name="backupLabel"/> per launch; if that backup fails the
        /// keys stay put and false is returned.
        /// </summary>
        internal static bool RetireBindings(string backupLabel, string retiredWhat, params ConfigEntryBase[] entries)
        {
            EnsureInitialized();
            if (entries == null || entries.Length == 0)
                return true;

            bool currentFileContainsRetiredValue = false;
            for (int index = 0; index < entries.Length; index++)
            {
                ConfigEntryBase entry = entries[index];
                if (entry != null
                    && _unifiedDocument.Contains(entry.Definition.Section, entry.Definition.Key))
                {
                    currentFileContainsRetiredValue = true;
                    break;
                }
            }

            if (currentFileContainsRetiredValue && File.Exists(UnifiedConfigPath)
                && !BackedUpBeforeRetiring.Contains(backupLabel))
            {
                try
                {
                    string archiveDirectory = Path.Combine(ConfigDirectoryPath, "Legacy");
                    Directory.CreateDirectory(archiveDirectory);
                    string archivePath = AvailableArchivePath(
                        archiveDirectory,
                        $"Y4NGZUpgrades.pre-{backupLabel}.cfg.bak");
                    File.Copy(UnifiedConfigPath, archivePath, overwrite: false);
                    BackedUpBeforeRetiring.Add(backupLabel);
                    Plugin.Log?.LogInfo(
                        $"[Config] Backed up {Y4NGZConfigLayout.UnifiedFileName} before retiring {retiredWhat}: '{archivePath}'.");
                }
                catch (Exception exception)
                {
                    Plugin.Log?.LogWarning(
                        $"[Config] Kept {retiredWhat} because the safety backup failed: {exception.Message}");
                    return false;
                }
            }

            int retired = 0;
            for (int index = 0; index < entries.Length; index++)
            {
                ConfigEntryBase entry = entries[index];
                if (entry != null && _unifiedRoot.Remove(entry.Definition))
                    retired++;
            }

            if (retired > 0)
                Plugin.Log?.LogInfo($"[Config] Retired {retired} {retiredWhat}.");
            return true;
        }

        internal static void CompleteMigration()
        {
            if (!_initialized || _completed)
                return;

            // This save is the transaction boundary: the one-time stamps are written only after
            // every live binding is safely represented in the unified file.
            RetireMovedGroupKeys();
            RetireSlideRestoreKeys();
            RetireDefuseKeys();
            RetireLegacyOrbitNameTagsKey();
            _unifiedRoot.Save();
            MarkXpSourceDefaults();
            MarkUpgradePriceDefaults();
            MarkLguClassTreesDefault();
            CompactUnifiedSections();
            _unifiedRoot.SaveOnConfigSet = true;
            _completed = true;
        }

        private static Y4NGZConfigScope OpenScope(
            string groupName,
            string keyPrefix,
            string previousKeyPrefix = null)
        {
            EnsureInitialized();
            // Keyed on the live identity (group + key prefix), never on the previous key prefix:
            // two rows can share a previous name, and keying on it would hand the second row the
            // first row's scope and bind its prices under the wrong prefix.
            string cacheKey = groupName + "\n" + keyPrefix;
            if (Scopes.TryGetValue(cacheKey, out Y4NGZConfigScope existing))
                return existing;

            var scope = new Y4NGZConfigScope(groupName, keyPrefix, previousKeyPrefix);
            Scopes[cacheKey] = scope;
            return scope;
        }

        private static void CompactUnifiedSections()
        {
            string source = UnifiedConfigPath;
            if (!File.Exists(source))
                return;

            var allowed = new HashSet<string>(
                Y4NGZConfigLayout.AllGroupNames(),
                StringComparer.OrdinalIgnoreCase);
            string[] lines = File.ReadAllLines(source);
            IReadOnlyList<string> kept = Y4NGZConfigSectionCompaction.KeepOnlyGroups(
                lines,
                allowed,
                out bool needsCompaction);
            if (!needsCompaction)
                return;

            string archiveDirectory = Path.Combine(ConfigDirectoryPath, "Legacy");
            string temporary = source + ".grouped.tmp";
            try
            {
                Directory.CreateDirectory(archiveDirectory);
                string archivePath = AvailableArchivePath(
                    archiveDirectory,
                    "Y4NGZUpgrades.pre-grouped.cfg.bak");
                File.Copy(source, archivePath, overwrite: false);

                if (File.Exists(temporary))
                    File.Delete(temporary);
                File.WriteAllLines(temporary, kept, new System.Text.UTF8Encoding(false));
                File.Replace(temporary, source, null);

                // Reload clears ConfigFile's orphan dictionary. Saving once more emits only the
                // live groups plus any user-authored keys already inside those groups.
                _unifiedRoot.Reload();
                _unifiedRoot.Save();
                Plugin.Log?.LogInfo(
                    $"[Config] Consolidated Gale into {Y4NGZConfigLayout.AllGroupNames().Count} groups. "
                    + $"Pre-grouped backup: '{archivePath}'.");
            }
            catch (Exception exception)
            {
                Plugin.Log?.LogWarning(
                    $"[Config] Grouped values saved, but old Gale sections could not be compacted safely: {exception.Message}");
            }
            finally
            {
                try
                {
                    if (File.Exists(temporary))
                        File.Delete(temporary);
                }
                catch
                {
                    // Best-effort cleanup; the .tmp extension is never presented by Gale.
                }
            }
        }

        private static string AvailableArchivePath(string directory, string fileName)
        {
            string candidate = Path.Combine(directory, fileName);
            if (!File.Exists(candidate))
                return candidate;

            string stem = Path.GetFileNameWithoutExtension(fileName);
            string extension = Path.GetExtension(fileName);
            for (int index = 2; ; index++)
            {
                candidate = Path.Combine(directory, stem + "-" + index + extension);
                if (!File.Exists(candidate))
                    return candidate;
            }
        }

        private static void EnsureInitialized()
        {
            if (!_initialized)
                throw new InvalidOperationException("Y4NGZ config files have not been initialized.");
        }
    }
}

using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace BoneroomsSpeedrunMod
{
    /// <summary>
    /// Speedrun categories. Escape is the classic floor run. Kill categories stop
    /// the timer when the named enemy dies, Death stops it when any player dies
    /// from anything. Admin list 2026-12-15: Skeleton, Skelequin, Skelephobia
    /// Ghost, Boomba, Decoy, Jason, Listener. Plain Ghost is excluded on purpose.
    ///
    /// Kill detection polls the escape controller enemyList plus the separate
    /// entity field every frame while a run is active, for category finishes
    /// and for kill toasts under the timer overlay. Every enemy class
    /// has a public State state field with a Dead value (verified in decomp;
    /// Listener has no isDead override, so state is the uniform signal). An
    /// enemy must be seen alive first, then Dead, so practice despawn (Kill All,
    /// No Monsters) never counts: the instance simply disappears. Respawn after
    /// death cannot refinish, the run is already finished.
    /// </summary>
    internal static class CategoryModule
    {
        internal sealed class Category
        {
            internal string Key;
            internal string Name;
            internal string TargetType;
        }

        internal static readonly Category[] All =
        {
            new Category { Key = "escape", Name = "Escape", TargetType = null },
            new Category { Key = "kill-skeleton", Name = "Kill Skeleton", TargetType = "scrSkeleton" },
            new Category { Key = "kill-skelequin", Name = "Kill Skelequin", TargetType = "scrSkelequin" },
            new Category { Key = "kill-skelephobia-ghost", Name = "Kill Skelephobia Ghost", TargetType = "scrSkelephobiaGhost" },
            new Category { Key = "kill-boomba", Name = "Kill Boomba", TargetType = "scrBoomba" },
            new Category { Key = "kill-decoy", Name = "Kill Decoy", TargetType = "scrDecoy" },
            new Category { Key = "kill-jason", Name = "Kill Jason", TargetType = "scrJason" },
            new Category { Key = "kill-listener", Name = "Kill Listener", TargetType = "scrListener" },
            new Category { Key = "death", Name = "Death", TargetType = null },
        };

        private static int _selectedIndex;
        private static readonly HashSet<int> SeenAlive = new HashSet<int>();
        private static readonly Dictionary<Type, FieldInfo> StateFields =
            new Dictionary<Type, FieldInfo>();
        private static readonly Dictionary<Type, int> DeadValues =
            new Dictionary<Type, int>();
        private static Type _gameControlType;
        private static FieldInfo _instanceField;
        private static FieldInfo _escapeField;
        private static FieldInfo _enemyListField;
        private static FieldInfo _entityField;
        private static bool _warned;

        internal static Category Selected => All[_selectedIndex];

        internal static int SelectedIndex => _selectedIndex;

        internal sealed class Toast
        {
            internal string Text;
            internal float ExpiresAt;
        }

        private static readonly List<Toast> ToastList = new List<Toast>();
        internal const float ToastSeconds = 5f;
        internal const int ToastMax = 3;

        private static readonly Dictionary<string, string> DisplayNames =
            new Dictionary<string, string>
            {
                { "scrSkeleton", "Skeleton" },
                { "scrSkelequin", "Skelequin" },
                { "scrSkelephobiaGhost", "Skelephobia Ghost" },
                { "scrGhost", "Ghost" },
                { "scrBoomba", "Boomba" },
                { "scrDecoy", "Decoy" },
                { "scrJason", "Jason" },
                { "scrListener", "Listener" },
            };

        internal static void AddToast(string text)
        {
            ToastList.Add(new Toast
            {
                Text = text,
                ExpiresAt = Time.unscaledTime + ToastSeconds,
            });
            while (ToastList.Count > ToastMax)
            {
                ToastList.RemoveAt(0);
            }
        }

        internal static void ClearToasts()
        {
            ToastList.Clear();
            SeenAlive.Clear();
        }

        /// <summary>Live toasts, oldest first. Expired ones are pruned here.</summary>
        internal static List<Toast> ActiveToasts()
        {
            float now = Time.unscaledTime;
            ToastList.RemoveAll(toast => now >= toast.ExpiresAt);
            return ToastList;
        }

        internal static Category ByKey(string key)
        {
            foreach (Category category in All)
            {
                if (category.Key == key)
                {
                    return category;
                }
            }

            return All[0];
        }

        /// <summary>Category change is free before the run, blocked mid-run, no latch.</summary>
        internal static void TrySelect(int index)
        {
            index = Math.Max(0, Math.Min(All.Length - 1, index));
            if (index == _selectedIndex)
            {
                return;
            }

            if (SeedModule.MidRun)
            {
                PracticeModule.ShowMessage("Category: locked mid-run.");
                SpeedrunModPlugin.Log.LogInfo("Category: change refused mid-run.");
                return;
            }

            _selectedIndex = index;
            SeenAlive.Clear();
            PracticeModule.ShowMessage("Category: " + Selected.Name + ".");
            SpeedrunModPlugin.Log.LogInfo("Category: selected " + Selected.Name + ".");
        }

        /// <summary>Compact selector arrows: cycle with wrap, mid-run blocked.</summary>
        internal static void Cycle(int delta)
        {
            int next = (_selectedIndex + delta) % All.Length;
            if (next < 0)
            {
                next += All.Length;
            }

            TrySelect(next);
        }

        internal static void OnRunStarted()
        {
            SeenAlive.Clear();
            ToastList.Clear();
        }

        /// <summary>Any player died from anything. God mode blocks before this fires.</summary>
        internal static void OnPlayerDeath(ulong playerId)
        {
            if (!TimerModule.InEscapeSession)
            {
                return;
            }

            if (TimerModule.RunActive && !TimerModule.RunFinished)
            {
                AddToast("Died " + TimerModule.Format(TimerModule.TotalSeconds));
            }

            if (TimerModule.RunCategoryKey == "death")
            {
                TimerModule.FinishCategoryEvent("player " + playerId + " died");
            }
        }

        internal static void Tick()
        {
            if (!TimerModule.InEscapeSession
                || !TimerModule.RunActive || TimerModule.RunFinished)
            {
                return;
            }

            Category category = ByKey(TimerModule.RunCategoryKey);

            try
            {
                object escape = GetEscapeScript();
                if (escape == null)
                {
                    return;
                }

                var present = new HashSet<int>();
                if (_enemyListField?.GetValue(escape) is IList enemies)
                {
                    foreach (object enemy in enemies)
                    {
                        if (CheckEnemy(enemy, category, present))
                        {
                            return;
                        }
                    }
                }

                object entity = _entityField?.GetValue(escape);
                if (entity != null && CheckEnemy(entity, category, present))
                {
                    return;
                }

                // Despawned instances leave the seen set without finishing.
                SeenAlive.IntersectWith(present);
            }
            catch (Exception ex)
            {
                if (!_warned)
                {
                    _warned = true;
                    SpeedrunModPlugin.Log.LogWarning(
                        "Category: kill poll failed: " + ex.Message);
                }
            }
        }

        /// <summary>True when this enemy just finished the run.</summary>
        private static bool CheckEnemy(object enemy, Category category, HashSet<int> present)
        {
            if (enemy == null || (enemy is UnityEngine.Object uo && uo == null))
            {
                return false;
            }

            Type type = enemy.GetType();

            int id = RuntimeHelpers.GetHashCode(enemy);
            present.Add(id);
            if (!StateFields.TryGetValue(type, out FieldInfo stateField))
            {
                stateField = AccessTools.Field(type, "state");
                StateFields[type] = stateField;
                Type stateType = stateField?.FieldType;
                DeadValues[type] = stateType != null && stateType.IsEnum
                    ? Convert.ToInt32(Enum.Parse(stateType, "Dead"))
                    : -1;
            }

            if (stateField == null)
            {
                return false;
            }

            int state = Convert.ToInt32(stateField.GetValue(enemy));
            if (state != DeadValues[type])
            {
                SeenAlive.Add(id);
                return false;
            }

            if (!SeenAlive.Contains(id))
            {
                // First sight already dead: not a kill we witnessed.
                return false;
            }

            SeenAlive.Remove(id);
            string display = DisplayNames.TryGetValue(type.Name, out string name)
                ? name
                : type.Name.StartsWith("scr") ? type.Name.Substring(3) : type.Name;
            AddToast("Killed " + display + " " +
                TimerModule.Format(TimerModule.TotalSeconds));
            if (type.Name == category.TargetType)
            {
                TimerModule.FinishCategoryEvent(category.TargetType + " died");
                return true;
            }

            return false;
        }

        private static object GetEscapeScript()
        {
            if (_gameControlType == null)
            {
                _gameControlType = AccessTools.TypeByName("scrGameControl");
                if (_gameControlType == null)
                {
                    return null;
                }

                _instanceField = AccessTools.Field(_gameControlType, "Instance");
                _escapeField = AccessTools.Field(_gameControlType, "gameEscapeScript");
            }

            object gameControl = _instanceField?.GetValue(null);
            object escape = gameControl == null ? null : _escapeField?.GetValue(gameControl);
            if (escape != null && _enemyListField == null)
            {
                _enemyListField = AccessTools.Field(escape.GetType(), "enemyList");
                _entityField = AccessTools.Field(escape.GetType(), "entity");
            }

            return escape;
        }
    }
}

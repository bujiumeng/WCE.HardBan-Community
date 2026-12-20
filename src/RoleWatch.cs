using System;
using System.Collections.Generic;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 1.0.30：身份变化静默期。
    ///
    /// 换老师 / 换学生（原生换老师、一键解控、房主手动改身份、重进房）会让服务端的
    /// 「连接 ↔ 单位」对应关系短暂错位，这段时间客户端发出的位置包、姿势包目标 UID
    /// 可能和自己的 UID 对不上，属于正常现象，之前会被当成「替别人同步坐标」。
    /// 这里每 0.5 秒采样一次全房玩家的师生身份：谁的身份变了就给谁 5 秒豁免，
    /// 同时给全房一个 3 秒身份豁免窗口。
    /// </summary>
    internal static class RoleWatch
    {
        internal static int Changes;

        static readonly Dictionary<ulong, bool> _teacher = new Dictionary<ulong, bool>();
        static float _next;

        internal static void Tick()
        {
            float now = Time.unscaledTime;
            if (now < _next) return;
            _next = now + 0.5f;
            try
            {
                var um = MonoSingletonT<UnitManager>.Instance;
                var pl = um != null ? um.playerList : null;
                if (pl == null) return;

                bool any = false;
                for (int i = 0; i < pl.Count; i++)
                {
                    var u = pl[i];
                    if (u == null || !u.isPlayer || AiDecoy.IsDecoy(u.UID)) continue;

                    bool t;
                    try { t = u.IsTeacher; } catch { continue; }

                    bool known;
                    if (_teacher.TryGetValue(u.UID, out known) && known != t)
                    {
                        any = true;
                        Changes++;
                        Core.BeginGrace(u.UID, 2f);
                        Debug.Log("[HardBan] 身份变化：" + Core.NameOf(u) + " → " + (t ? "老师" : "学生")
                            + "，该玩家 2 秒内不判位置/抓人");
                    }
                    _teacher[u.UID] = t;
                }

                if (any)
                {
                    Core.BeginIdentityGrace(4f);
                    AiDecoy.NoteRoleChanged();
                    Debug.Log("[HardBan] 全房身份豁免 4 秒（有人换了师生身份）");
                }

                if (_teacher.Count > 128) Prune();
            }
            catch { }
        }

        static void Prune()
        {
            try
            {
                var um = MonoSingletonT<UnitManager>.Instance;
                var pl = um != null ? um.playerList : null;
                if (pl == null) { _teacher.Clear(); return; }

                var live = new HashSet<ulong>();
                for (int i = 0; i < pl.Count; i++) if (pl[i] != null) live.Add(pl[i].UID);

                var dead = new List<ulong>();
                foreach (var kv in _teacher) if (!live.Contains(kv.Key)) dead.Add(kv.Key);
                for (int i = 0; i < dead.Count; i++) _teacher.Remove(dead[i]);
            }
            catch { }
        }

        internal static void Forget(ulong uid) { _teacher.Remove(uid); }

        internal static void ResetSession()
        {
            _teacher.Clear();
            _next = 0f;
        }
    }
}

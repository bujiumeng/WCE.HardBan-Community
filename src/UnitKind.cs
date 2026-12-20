using System;

namespace WceHardBan
{
    /// <summary>
    /// 单位分类：只把真正的「实物道具」当成客户端可以删除 / 搬动的东西。
    /// 玩家、NPC、教室设施（桌椅柜门电梯）、黑板、教学物、处罚木桩都不算道具。
    /// 手电筒（412）必须放行：它是教师端本地建、本地拆的挂身物件，
    /// 每次上课切状态时客户端的 RefreshTeacherFlashlight 会主动 SyncBack 拆掉它。
    /// </summary>
    internal static class UnitKind
    {
        internal static bool IsProp(Unit u)
        {
            if (u == null) return false;
            EUnitSubType st;
            try { st = u.UnitSubType; } catch { return false; }
            switch (st)
            {
                case EUnitSubType.ExamPaper:          // 323 考卷
                case EUnitSubType.Plunger:            // 314 搋子
                case EUnitSubType.SportsEquipment:    // 319 体育器材
                case EUnitSubType.Chalk:              // 402 粉笔（含飞行中的粉笔投射物）
                case EUnitSubType.Flashlight:         // 412 教师手电筒
                case EUnitSubType.Pen:                // 501 笔
                case EUnitSubType.Book:               // 502 书
                case EUnitSubType.Food:               // 601 食物
                case EUnitSubType.BubbleGum:          // 602 泡泡糖
                case EUnitSubType.Phone:              // 603 手机
                case EUnitSubType.Smoke:              // 604 烟雾弹
                case EUnitSubType.Balloon:            // 605 气球
                case EUnitSubType.Flashbang:          // 606 闪光弹
                case EUnitSubType.Ink:                // 607 墨水
                case EUnitSubType.HotPotIngredient:   // 608 火锅料
                case EUnitSubType.ToiletFood:         // 609 厕所食物
                case EUnitSubType.HotPotPlate:        // 610 盘子
                case EUnitSubType.ExamAnswerBook:     // 611 答题册
                case EUnitSubType.ExamCheatSheet:     // 612 小抄
                case EUnitSubType.Taser:              // 613 电击枪
                case EUnitSubType.InvisibilityPotion: // 614 隐身药水
                case EUnitSubType.ShrinkPotion:       // 616 缩小药水
                case EUnitSubType.FakeClassBell:      // 617 假上课铃
                case EUnitSubType.Drone:              // 618 无人机
                case EUnitSubType.DroneAirframe:      // 619 无人机机架
                case EUnitSubType.Pliers:             // 620 钳子
                case EUnitSubType.Broom:              // 621 扫帚（正常手持/扫地，不能当设施挂人）
                    return true;
                default:
                    return false;
            }
        }

        internal static bool IsPillar(Unit u)
        {
            if (u == null) return false;
            try { return u.UnitSubType == EUnitSubType.PunishPillar; } catch { return false; }
        }

        /// <summary>给日志用的中文分类名。</summary>
        internal static string Describe(Unit u)
        {
            if (u == null) return "空单位";
            try
            {
                if (u.isPlayer) return u.IsTeacher ? "教师单位" : "学生单位";
                return u.UnitSubType.ToString() + "（" + (int)u.UnitSubType + "）";
            }
            catch { return "未知单位"; }
        }
    }
}

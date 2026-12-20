using UnityEngine;
using UnityEngine.UI;

namespace WceHardBan
{
    /// <summary>
    /// 挂在房间列表条目的名字 Text 上，记住原始文本与“是否是我的房间”。
    /// 关键：别人房间已经带富文本标签时原样保留，不能因为本机开关关着就把别人的彩色剥掉。
    /// </summary>
    public sealed class RoomNameTag : MonoBehaviour
    {
        internal Text Txt;
        internal string Plain = "";
        internal string Raw = "";
        internal string RoomCode;
        internal bool Mine;
        internal bool Colored;

        internal void Apply()
        {
            if (Txt == null) return;
            Txt.supportRichText = true;

            if (Mine)
            {
                Txt.text = Colored && Sw.RoomNameRainbow ? RoomNameText.Decorate(Plain) : Plain;
                return;
            }

            // 不是自己的房间：保留服务端原始字符串（可能已经带别人的颜色标签）
            Txt.text = string.IsNullOrEmpty(Raw) ? Plain : Raw;
        }
    }
}

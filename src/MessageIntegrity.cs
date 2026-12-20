using System;
using Mirror;
using UnityEngine;

namespace WceHardBan
{
    // 使用当前游戏已注册的写入器测量正常消息。只读取消息头和数组长度，始终还原读取位置。
    internal static class MessageIntegrity
    {
        static ushort _slashId;
        static int _fixed, _width;
        static bool _ready;

        internal static bool Ready => _ready;

        internal static void Boot()
        {
            _ready = false;
            try
            {
                _slashId = NetworkMessages.GetId<TeacherSlashEnd_C2S>();
                int size = Measure(null);
                int empty = Measure(Array.Empty<ulong>());
                int one = Measure(new ulong[1]);
                int two = Measure(new ulong[2]);
                _fixed = empty - 1;
                _width = one - empty;
                if (size != empty || _fixed <= 2 || _width <= 0 || two - one != _width)
                    throw new InvalidOperationException("游戏序列化格式不匹配");
                _ready = true;
                Debug.Log("[HardBan] 已按当前游戏核对教师动作消息格式");
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[HardBan] 教师动作格式待核对，保留游戏原生读取 " + ex.GetType().Name);
            }
        }

        static int Measure(ulong[] targets)
        {
            using (var writer = NetworkWriterPool.Get())
            {
                NetworkMessages.Pack(new TeacherSlashEnd_C2S { eraserTargetUIDs = targets }, writer);
                return writer.Position;
            }
        }

        // 上层只丢弃当前不完整的消息，不据此处罚。不同版本的客户端也可能使用不同格式。
        internal static bool ReadHeader(NetworkReader reader, out ushort id)
        {
            id = 0;
            int saved = reader.Position;
            try
            {
                if (reader.Remaining < 2) return false;
                id = reader.ReadUShort();
                if (!_ready || id != _slashId) return true;
                if (reader.Remaining < _fixed - 2 + 1) return false;
                reader.Position = saved + _fixed;
                ulong length = Compression.DecompressVarUInt(reader);
                return length == 0 || length - 1 <= (ulong)(reader.Remaining / _width);
            }
            catch (Exception) { return false; }
            finally { reader.Position = saved; }
        }
    }
}

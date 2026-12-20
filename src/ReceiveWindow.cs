using System;

namespace WceHardBan
{
    // 只汇总完整的一秒。高帧率、集中补发和长帧都不能把不足一秒的样本外推为持续压力。
    internal struct ReceiveWindow
    {
        float _start, _last, _burst;
        int _recent, _burstCount, _over;
        bool _started, _trimmed;
        internal int Count { get; private set; }
        internal int Consecutive => _over;
        internal int LastRate(float now) => _started && now >= _last && now - _last <= 1.1f ? _recent : 0;

        internal bool Observe(float now, int limit, int required)
        {
            if (!_started || now < _last || now - _start >= 2f)
            {
                this = default;
                _started = true;
                _start = _last = _burst = now;
            }
            _last = now;
            float duration = now - _start;
            bool excess = false;
            if (duration >= 1f)
            {
                _recent = (int)(Count / duration);
                _over = _recent > limit ? Math.Min(required, _over + 1) : 0;
                excess = _over >= required;
                _last = _start = now;
                Count = 0;
            }
            if (Count < int.MaxValue) Count++;
            return excess;
        }

        // 可靠通道承载离座、挂载和关键位置。给短时补发留出有界余量，仍参与持续速率检测。
        internal bool BeyondBurst(float now, float interval, int limit, out bool first, bool reliable = false)
        {
            if (now < _burst || now - _burst >= interval)
            {
                _burst = now;
                _burstCount = 0;
                _trimmed = false;
            }
            if (_burstCount < int.MaxValue) _burstCount++;
            int cap = reliable ? limit * 2 : limit;
            first = _burstCount > cap && !_trimmed;
            if (_burstCount > cap) _trimmed = true;
            return _burstCount > cap;
        }
    }
}

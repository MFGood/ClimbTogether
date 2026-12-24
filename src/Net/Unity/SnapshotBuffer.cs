using System;

namespace ClimbTogether.Networking
{
    public sealed class SnapshotBuffer<T>
    {
        public delegate T Lerp(in T a, in T b, float t);

        private readonly T[] _states;
        private readonly double[] _times;
        private int _count, _head;
        private readonly Lerp _lerp;
        private double _lastRender = double.NegativeInfinity;
        private bool _lastExtrapolated;

        public static double InterpolationDelay = 0.1;
        public double MaxExtrapolation = 0.25;
        public const double MinExtrapolationSpan = 0.015;
        public const float MaxExtrapolationT = 2f;
        public const double MaxCorrectionAge = 0.5;

        public SnapshotBuffer(Lerp lerp, int capacity = 32)
        {
            _lerp = lerp ?? throw new ArgumentNullException(nameof(lerp));
            _states = new T[capacity]; _times = new double[capacity];
        }

        public int Count => _count;

        public void Clear() { _count = 0; _head = 0; _lastRender = double.NegativeInfinity; _lastExtrapolated = false; }

        public bool PushCorrected(double time, in T state, out T shown, out T corrected)
        {
            shown = default; corrected = default;
            bool correct = _lastExtrapolated && _count > 0 && time > _times[_head]
                && Net.Time - InterpolationDelay - _lastRender < MaxCorrectionAge;
            if (correct) SampleAt(_lastRender, out shown);
            Push(time, in state);
            if (!correct) return false;
            SampleAt(_lastRender, out corrected);
            return true;
        }

        public void Push(double time, in T state)
        {
            if (_count > 0 && time <= _times[_head])
            {
                return;
            }
            _head = (_head + 1) % _states.Length;
            _states[_head] = state; _times[_head] = time;
            if (_count < _states.Length) _count++;
        }

        private int Idx(int ageFromNewest) => (_head - ageFromNewest + _states.Length) % _states.Length;

        public bool Sample(double renderTime, out T result)
        {
            _lastRender = renderTime;
            _lastExtrapolated = _count > 0 && renderTime > _times[_head];
            return SampleAt(renderTime, out result);
        }

        private bool SampleAt(double renderTime, out T result)
        {
            result = default;
            if (_count == 0) return false;
            if (_count == 1 || renderTime >= _times[_head])
            {
                if (_count >= 2 && renderTime > _times[_head])
                {
                    int a = Idx(1), b = _head;
                    double span = Math.Max(_times[b] - _times[a], MinExtrapolationSpan);
                    double over = Math.Min(renderTime - _times[b], MaxExtrapolation);
                    result = _lerp(in _states[a], in _states[b], Math.Min((float)(1.0 + over / span), MaxExtrapolationT));
                    return true;
                }
                result = _states[_head];
                return true;
            }
            for (int age = 1; age < _count; age++)
            {
                int older = Idx(age), newer = Idx(age - 1);
                if (_times[older] <= renderTime)
                {
                    double span = _times[newer] - _times[older];
                    float t = span > 1e-6 ? (float)((renderTime - _times[older]) / span) : 1f;
                    result = _lerp(in _states[older], in _states[newer], t);
                    return true;
                }
            }
            result = _states[Idx(_count - 1)];
            return true;
        }

        public bool SampleNow(out T result) => Sample(Net.Time - InterpolationDelay, out result);
    }
}

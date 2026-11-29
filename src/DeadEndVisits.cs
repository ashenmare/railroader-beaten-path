using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace BeatenPath
{
    // 1.0.9: the bookkeeping behind "a dead-end visit is a pass", kept free of game and Unity types so tests/ can compile
    // this file alone. Traffic.cs and DeadEnd.cs feed it from the game's traffic loop.
    //
    // A car that runs into a dead-end segment usually stops partway and backs out, so the share of the segment it
    // covers rarely adds up to one pass, and the stub beyond the last car gets nothing (Nexus report, 1.0.8). So while a
    // car is on a dead-end segment its samples are added up here (tons x covered, the same product the per-sample credit
    // pays), and when the visit ends the caller tops it up to one full pass: tons - done, never below 0. One visit gives
    // at most one pass on top of what the samples paid; a visit that already covered the whole segment gets nothing more.
    //
    // A visit ends with its top-up when the car is seen in a later sample and not on that segment anywhere in that
    // sample: it has left (a straddling car is passed to the game's ApplyTraffic twice in one sample, front then rear, so
    // a visit can't end on the front call alone). A car seen on the segment without being paid (stopped with v = 0,
    // derailed) still counts as on it (Seen with the segment), so stopping in the spur never ends a visit early.
    // A visit that just goes quiet for TimeoutSamples samples (a cut parked in the spur, which the game
    // stops sampling, or a car that was removed) is dropped WITHOUT a top-up: only a car seen leaving earns its pass.
    // So a cut left in a spur for hours earns its one pass when it's pulled (moving again opens a fresh visit), and a
    // parked car nudged by a coupling earns nothing for the nudge.
    //
    // "tons" is the most the game passed for this car on this segment during the visit: the car's weight when it was
    // wholly on it, half when it only ever straddled the segment's end (the game splits a straddling car's tons across
    // both segments, and that split is kept).
    //
    // Bounded: at most `capacity` cars, each with at most two open visits (a car is on at most two segments at once);
    // a car that doesn't fit isn't tracked and its samples still pay as before. Preallocated: no allocation after the
    // constructor. Never throws on its own inputs.
    internal sealed class DeadEndVisits<TCar, TSeg> where TCar : class where TSeg : class
    {
        // Samples of the game's traffic loop (one every 5 s while any car moves): 120 is ten minutes. Long enough that a
        // car stopping to couple or uncouple in the spur stays one visit, short enough that a parked cut gets its pass.
        internal const int TimeoutSamples = 120;

        private struct Visit
        {
            internal TSeg Segment;   // null: no visit in this place
            internal float Tons;     // the most tons the game passed for this car on this segment in the visit
            internal float Done;     // sum of tons x covered over the visit's samples
            internal int LastOn;     // the last sample the car was on the segment
        }

        private struct Slot
        {
            internal TCar Car;
            internal int LastSeen;   // the last sample the car was seen anywhere
            internal Visit A, B;
        }

        private readonly Dictionary<TCar, int> _index;
        private readonly Slot[] _slots;
        private int _count;
        private int _sample;
        private double _frame;
        private bool _started;
        private readonly TSeg[] _closedSegment;
        private readonly float[] _closedTons;
        private readonly TCar[] _closedCar;          // for the debug log's close line only
        private readonly float[] _closedVisitTons;   // the same: the visit's tons (one full pass)
        private int _closedCount;

        internal DeadEndVisits(int capacity)
        {
            if (capacity < 1) capacity = 1;
            _index = new Dictionary<TCar, int>(capacity, ByReference<TCar>.Instance);
            _slots = new Slot[capacity];
            _closedSegment = new TSeg[capacity * 2];
            _closedTons = new float[capacity * 2];
            _closedCar = new TCar[capacity * 2];
            _closedVisitTons = new float[capacity * 2];
        }

        // For the debug log only (they change nothing): visits opened, visits that ended with the car seen leaving and
        // nothing short of a pass (the samples had paid it all), and visits dropped without a top-up (gone quiet for
        // TimeoutSamples, or open when Clear ran).
        internal int Opened, Full, Dropped;

        internal int Cars => _count;
        internal int Capacity => _slots.Length;

        // Call first on every traffic call, with an id that's the same for every call in one sample and different between
        // samples (the game's fixed time: one sample is one synchronous pass of the loop, samples are 5 s apart). On the first call of a new sample it ends the visits that are over and returns how
        // many need a top-up, read with Closed(i) before the next Advance; otherwise 0.
        internal int Advance(double frame)
        {
            ForgetClosed();
            if (_started && frame == _frame) return 0;
            _started = true;
            _frame = frame;
            _sample++;
            for (int i = _count - 1; i >= 0; i--)
            {
                ref Slot s = ref _slots[i];
                EndIfOver(ref s.A, s.LastSeen, s.Car);
                EndIfOver(ref s.B, s.LastSeen, s.Car);
                if (s.A.Segment == null && s.B.Segment == null) RemoveAt(i);
            }
            return _closedCount;
        }

        // The i-th visit Advance just ended: its segment and the tons short of one full pass (above 0).
        internal void Closed(int i, out TSeg segment, out float tonsShort)
        {
            segment = _closedSegment[i];
            tonsShort = _closedTons[i];
        }

        // The same visit's car and its tons (one full pass), for the debug log's close line: the samples paid
        // visitTons - tonsShort.
        internal void ClosedDetail(int i, out TCar car, out float visitTons)
        {
            car = _closedCar[i];
            visitTons = _closedVisitTons[i];
        }

        private void ForgetClosed()
        {
            for (int i = 0; i < _closedCount; i++) { _closedSegment[i] = null; _closedCar[i] = null; }
            _closedCount = 0;
        }

        // The car was passed to the game's traffic call this sample, on segment, whether or not the game paid for it.
        // Never opens a visit (a parked car with its handbrake set earns nothing); an open visit on segment stays open.
        internal void Seen(TCar car, TSeg segment)
        {
            if (car == null || !_index.TryGetValue(car, out int i)) return;
            ref Slot s = ref _slots[i];
            s.LastSeen = _sample;
            if (segment == null) return;
            if (ReferenceEquals(s.A.Segment, segment)) s.A.LastOn = _sample;
            else if (ReferenceEquals(s.B.Segment, segment)) s.B.LastOn = _sample;
        }

        // The car is on a dead-end segment this sample and the game paid tons x covered for it. False if it isn't
        // tracked (the book is full, or the car already has two other open visits).
        internal bool On(TCar car, TSeg segment, float tons, float covered)
        {
            if (car == null || segment == null || !(tons > 0f) || !(covered >= 0f)) return false;
            if (!_index.TryGetValue(car, out int i))
            {
                if (_count >= _slots.Length) return false;
                i = _count++;
                _slots[i] = new Slot { Car = car };
                _index.Add(car, i);
            }
            ref Slot s = ref _slots[i];
            s.LastSeen = _sample;
            if (ReferenceEquals(s.A.Segment, segment)) { Add(ref s.A, tons, covered); return true; }
            if (ReferenceEquals(s.B.Segment, segment)) { Add(ref s.B, tons, covered); return true; }
            if (s.A.Segment == null) { Open(ref s.A, segment, tons, covered); return true; }
            if (s.B.Segment == null) { Open(ref s.B, segment, tons, covered); return true; }
            return false;
        }

        // Forget every open visit without a top-up (world unload, mod unload, the setting turned off).
        internal void Clear()
        {
            _index.Clear();
            for (int i = 0; i < _count; i++)
            {
                if (_slots[i].A.Segment != null) Dropped++;
                if (_slots[i].B.Segment != null) Dropped++;
                _slots[i] = default;
            }
            ForgetClosed();
            _count = 0;
            _started = false;
        }

        private void Open(ref Visit v, TSeg segment, float tons, float covered)
        {
            Opened++;
            v.Segment = segment;
            v.Tons = 0f;
            v.Done = 0f;
            Add(ref v, tons, covered);
        }

        private void Add(ref Visit v, float tons, float covered)
        {
            if (tons > v.Tons) v.Tons = tons;
            v.Done += tons * covered;
            v.LastOn = _sample;
        }

        private void EndIfOver(ref Visit v, int lastSeen, TCar car)
        {
            if (v.Segment == null) return;
            bool left = lastSeen > v.LastOn;
            if (!left && _sample - v.LastOn <= TimeoutSamples) return;
            if (!left) Dropped++;
            float shortBy = v.Tons - v.Done;
            if (left && !(shortBy > 0f)) Full++;
            // The buffer holds two visits per car, the most there can be, so it is never full; the test stays as a guard.
            if (left && shortBy > 0f && _closedCount < _closedTons.Length)
            {
                _closedSegment[_closedCount] = v.Segment;
                _closedTons[_closedCount] = shortBy;
                _closedCar[_closedCount] = car;
                _closedVisitTons[_closedCount] = v.Tons;
                _closedCount++;
            }
            v = default;
        }

        private void RemoveAt(int i)
        {
            _index.Remove(_slots[i].Car);
            int last = _count - 1;
            if (i != last)
            {
                _slots[i] = _slots[last];
                _index[_slots[i].Car] = i;
            }
            _slots[last] = default;
            _count = last;
        }
    }

    // Reference identity for dictionary keys: the game's Car is a Unity object, whose == and Equals ask the engine.
    internal sealed class ByReference<T> : IEqualityComparer<T> where T : class
    {
        internal static readonly ByReference<T> Instance = new ByReference<T>();
        public bool Equals(T x, T y) => ReferenceEquals(x, y);
        public int GetHashCode(T obj) => RuntimeHelpers.GetHashCode(obj);
    }
}

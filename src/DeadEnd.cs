using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Game.Events;
using Game.Mow;
using Model;
using Track;
using UnityEngine;

namespace BeatenPath
{
    // 1.0.9, "Dead-end visit is a pass" (Settings.deadEndVisitIsPass, on by default): a car's visit to a dead-end segment
    // counts as one full pass over it (DeadEndVisits.cs has the accounting). Everything here is called from Traffic.Credit
    // inside its own try, so a game change that breaks it costs only this feature, never the per-ton clearing.
    //
    // A dead end is a segment one of whose end nodes has no other segment connected in Graph.Current, the view trains
    // run on (complete track in enabled groups; TrainController moves and couples cars on it). Not Graph.SegmentsConnectedTo,
    // which reads the All view: a spur whose continuation is unbuilt or in a disabled group would count as through track
    // there, though no train can pass. A turntable's ring node is never a dead end: the bridge rewires itself as it turns
    // (Graph.RewireSegment, which publishes no rebuild), so the lead and stall ends stay through track and a roundhouse
    // stall is a dead end only by its back wall.
    //
    // The answer is cached per segment and dropped when the game rebuilds the graph's collections (GraphDidRebuildCollections:
    // rails laid on a construction segment, a track group enabled) and on a new world (another Graph.Shared). The open
    // visits are dropped, without a top-up, when the world unloads (GraphWillUnloadEvent, and the same identity check), when
    // the mod unloads, and when the setting is turned off. If the game's events can't be subscribed, the cache holds for
    // the world and the log says so once.
    internal static class DeadEnd
    {
        private const int MaxCars = 512;          // open visits: far above the cars on a railroad's spurs at once
        private const int MaxSegments = 16384;    // cached answers: the stock map has 1,901 segments

        private static readonly DeadEndVisits<Car, TrackSegment> Book = new DeadEndVisits<Car, TrackSegment>(MaxCars);
        private static readonly Dictionary<TrackSegment, bool> IsDeadEnd = new Dictionary<TrackSegment, bool>(4096, ByReference<TrackSegment>.Instance);
        private static Graph _graph;
        private static TrackConditionController _controller;
        private static bool _graphChanged;
        private static bool _saidFull;   // the full-book line is built once, not per sample
        private static IDisposable _onRebuild, _onUnload;

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Start()
        {
            Stop();
            _onRebuild = EventBus.Subscribe<GraphDidRebuildCollections>(OnRebuild);
            _onUnload = EventBus.Subscribe<GraphWillUnloadEvent>(OnUnload);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Stop()
        {
            IDisposable a = _onRebuild, b = _onUnload;
            _onRebuild = null;
            _onUnload = null;
            try { a?.Dispose(); } catch (Exception) { }
            try { b?.Dispose(); } catch (Exception) { }
            _saidFull = false;
            Clear();
        }

        // Drops the open visits and the cache. No game calls, so it's safe from any catch path.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Clear()
        {
            int dropped = Book.Dropped;
            Book.Clear();
            if (DebugLog.On && Book.Dropped != dropped) LogDrop("clear", Book.Dropped - dropped);
            IsDeadEnd.Clear();
            _graph = null;
            _controller = null;
            _graphChanged = false;
        }

        private static void OnRebuild(GraphDidRebuildCollections _) { _graphChanged = true; }

        private static void OnUnload(GraphWillUnloadEvent _) { Clear(); }

        // First on every traffic call while the setting is on: a new world or a rebuilt graph drops what's stale, a new
        // sample ends the visits that are over and tops each up to one pass, and the car is marked seen.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Begin(TrackConditionController controller, Car car, TrackSegment segment, Settings settings)
        {
            Graph graph = Graph.Shared;
            if (!ReferenceEquals(graph, _graph) || !ReferenceEquals(controller, _controller))
            {
                Clear();
                _graph = graph;
                _controller = controller;
                if (graph != null && DebugLog.On) SayCount(graph);
            }
            else if (_graphChanged)
            {
                _graphChanged = false;
                IsDeadEnd.Clear();
            }
            Ends(controller, car, segment, settings, Time.fixedTimeAsDouble);   // constant through one synchronous sample, even under fast-forward
        }

        // The visits that are over as of this sample (frame is the same for every call in one sample): each one short of a
        // pass is topped up, then the car is marked seen. Apart from Begin so tools/drive can run it off the game, where
        // Unity's clock can't be read.
        private static void Ends(TrackConditionController controller, Car car, TrackSegment segment, Settings settings, double frame)
        {
            int full = Book.Full, dropped = Book.Dropped;
            int ended = Book.Advance(frame);
            for (int i = 0; i < ended; i++)
            {
                Book.Closed(i, out TrackSegment closed, out float tonsShort);
                if (DebugLog.On) LogClose(i, closed, tonsShort);
                Traffic.TopUp(controller, closed, tonsShort, settings);
            }
            if (DebugLog.On) LogEnds(Book.Full - full, Book.Dropped - dropped);
            Book.Seen(car, segment);
        }

        // The car is on segment this sample and the game paid tons x covered there. Records it if segment is a dead end.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void On(Car car, TrackSegment segment, float tons, float covered)
        {
            if (!Is(segment)) return;
            int opened = Book.Opened;
            bool tracked = Book.On(car, segment, tons, covered);
            if (DebugLog.On && Book.Opened != opened) LogOpen(car, segment, tons);
            if (!tracked && !_saidFull && Book.Cars >= Book.Capacity)
            {
                _saidFull = true;
                Main.LogOnce("deadend-full", "Beaten Path: more than " + Book.Capacity + " cars on dead-end track at once; the rest count by distance covered only");
            }
        }

        private static bool Is(TrackSegment segment)
        {
            if (IsDeadEnd.TryGetValue(segment, out bool deadEnd)) return deadEnd;
            deadEnd = Compute(segment);
            if (IsDeadEnd.Count >= MaxSegments) IsDeadEnd.Clear();
            IsDeadEnd.Add(segment, deadEnd);
            return deadEnd;
        }

        private static bool Compute(TrackSegment segment)
        {
            Graph graph = _graph;
            if (graph == null || segment == null) return false;
            IGraphView live = graph.Current;
            return Open(live, segment, segment.a) || Open(live, segment, segment.b);
        }

        // True when nothing but segment is connected at node in the live view (indexed: no enumerator allocated).
        private static bool Open(IGraphView live, TrackSegment segment, TrackNode node)
        {
            if (node == null || !ReferenceEquals(node.turntable, null)) return false;
            IReadOnlyList<TrackSegment> connected = live.SegmentsConnectedTo(node);
            if (connected == null) return false;
            for (int i = 0; i < connected.Count; i++)
                if (!ReferenceEquals(connected[i], segment)) return false;
            return true;
        }

        // Once per world, so the log shows the graph read worked: how many built right-of-way segments end at a buffer.
        private static void SayCount(Graph graph)
        {
            int all = 0, deadEnds = 0;
            foreach (TrackSegment segment in graph.Segments)
            {
                if (segment == null || !segment.IsRightOfWay || segment.ConstructionState != TrackConstructionState.Complete) continue;
                all++;
                if (Is(segment)) deadEnds++;
            }
            if (DebugLog.On) LogDeadEnds(deadEnds, all);
        }

        // The debug log's lines. Callers test DebugLog.On, and Player.log gets none of them. A log
        // that fails never reaches the traffic loop.
        private static void LogDeadEnds(int deadEnds, int all)
        {
            try { DebugLog.Event(Main.Id, "deadends", "deadEnds", deadEnds, "builtSegments", all); } catch (Exception) { }
        }

        private static void LogOpen(Car car, TrackSegment segment, float tons)
        {
            try { DebugLog.Event(Main.Id, "visit-open", "seg", segment.id, "car", car.id, "tons", tons); } catch (Exception) { }
        }

        // A visit that ended short of one pass: the car, the pass it is owed (visitTons, the most tons the game passed for it
        // there), what its samples paid, and the top-up that makes up the rest. The top-up's own credit line follows.
        private static void LogClose(int i, TrackSegment segment, float tonsShort)
        {
            try
            {
                Book.ClosedDetail(i, out Car car, out float visitTons);
                DebugLog.Event(Main.Id, "visit-close", "seg", segment.id, "car", ReferenceEquals(car, null) ? null : car.id,
                    "visitTons", visitTons, "paidTons", visitTons - tonsShort, "topUpTons", tonsShort);
            }
            catch (Exception) { }
        }

        // Visits that ended with the car seen leaving and nothing short (the samples had paid a full pass), and visits dropped
        // with no top-up (quiet for TimeoutSamples samples).
        private static void LogEnds(int full, int dropped)
        {
            try
            {
                if (full > 0) DebugLog.Event(Main.Id, "visit-full", "visits", full, "topUpTons", 0f);
                if (dropped > 0) DebugLog.Event(Main.Id, "visit-drop", "reason", "timeout", "visits", dropped);
            }
            catch (Exception) { }
        }

        private static void LogDrop(string reason, int visits)
        {
            try { DebugLog.Event(Main.Id, "visit-drop", "reason", reason, "visits", visits); } catch (Exception) { }
        }
    }
}

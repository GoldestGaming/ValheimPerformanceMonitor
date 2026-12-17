using System;
using System.Collections.Generic;
using System.Linq;

namespace ValheimPerformanceMonitor.Core
{
    // Game events stamped with the frame number they happened in. Fixed arrays: adding never allocates.
    public sealed class EventLog
    {
        private readonly int[] frames, codes, values;
        public int Count { get; private set; }
        public bool Overflowed { get; private set; }
        public int Capacity { get { return frames.Length; } }

        public EventLog(int capacity) { frames = new int[capacity]; codes = new int[capacity]; values = new int[capacity]; }

        public void Add(int frame, int code, int value)
        {
            if (Count >= frames.Length) { Overflowed = true; return; }
            frames[Count] = frame; codes[Count] = code; values[Count] = value;
            Count++;
        }

        public int Frame(int i) { return frames[i]; }
        public int Code(int i) { return codes[i]; }
        public int Value(int i) { return values[i]; }
        public void Clear() { Count = 0; Overflowed = false; }
    }

    public sealed class CauseTotal
    {
        public string Cause { get; internal set; }
        public int Events { get; internal set; }
        public int Hitches { get; internal set; }
        public double ExcessMs { get; internal set; }
    }

    // Labels hitches with the game events that happened in the slow frame. Frame i of a run is
    // recorded in the Update of game frame F (frames[i] = F) with the previous frame's duration, so an
    // event stamped with game frame E made the frame recorded at F = E + 1 slow.
    public sealed class CauseLabeler
    {
        private readonly string[] names;
        private readonly Dictionary<int, List<int>> byIndex = new Dictionary<int, List<int>>();
        private readonly Dictionary<int, int> valueSum = new Dictionary<int, int>();
        private readonly int[] eventCounts;

        public CauseLabeler(string[] codeNames) { names = codeNames; eventCounts = new int[codeNames.Length]; }

        // recordedFrames[i] is the game frame number seen when run frame i was recorded.
        public void Build(int[] recordedFrames, int recordedCount, EventLog events)
        {
            byIndex.Clear(); valueSum.Clear();
            Array.Clear(eventCounts, 0, eventCounts.Length);
            var indexOfFrame = new Dictionary<int, int>(recordedCount);
            for (int i = 0; i < recordedCount; i++) indexOfFrame[recordedFrames[i]] = i;
            for (int e = 0; e < events.Count; e++)
            {
                int code = events.Code(e);
                if (code < 0 || code >= names.Length) continue;
                int index;
                if (!indexOfFrame.TryGetValue(events.Frame(e) + 1, out index)) continue;
                eventCounts[code]++;
                List<int> list;
                if (!byIndex.TryGetValue(index, out list)) byIndex[index] = list = new List<int>();
                if (!list.Contains(code)) list.Add(code);
                int key = index * names.Length + code, sum;
                valueSum.TryGetValue(key, out sum);
                valueSum[key] = sum + events.Value(e);
            }
        }

        public int EventsFor(int code) { return eventCounts[code]; }

        // "zone_spawn;objects_created:42;" or "".
        public string Labels(int index)
        {
            List<int> list;
            if (!byIndex.TryGetValue(index, out list)) return "";
            string labels = "";
            foreach (int code in list)
            {
                int sum;
                valueSum.TryGetValue(index * names.Length + code, out sum);
                labels += names[code] + (sum > 1 ? ":" + sum.ToString(System.Globalization.CultureInfo.InvariantCulture) : "") + ";";
            }
            return labels;
        }

        public bool Has(int index) { return byIndex.ContainsKey(index); }

        // Per cause: events in the run, hitches it was present in and the time those hitches lost
        // over the recent median frame. A hitch with two causes counts for both.
        public List<CauseTotal> Totals(IList<Hitch> hitches)
        {
            var totals = names.Select((n, code) => new CauseTotal { Cause = n, Events = eventCounts[code] }).ToArray();
            foreach (Hitch h in hitches)
            {
                List<int> list;
                if (!byIndex.TryGetValue(h.FrameIndex, out list)) continue;
                foreach (int code in list)
                {
                    totals[code].Hitches++;
                    totals[code].ExcessMs += Math.Max(0, h.Ms - h.BaselineMs);
                }
            }
            return totals.Where(t => t.Events > 0).OrderByDescending(t => t.ExcessMs).ThenByDescending(t => t.Events).ToList();
        }
    }
}

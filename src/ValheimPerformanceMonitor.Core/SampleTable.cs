using System;

namespace ValheimPerformanceMonitor.Core
{
    // Fixed-column table of periodic samples. Allocated before a run; rows add without
    // managed allocation. NaN marks a missing value.
    public sealed class SampleTable
    {
        private readonly double[] values;
        public string[] Columns { get; private set; }
        public int Capacity { get; private set; }
        public int Count { get; private set; }
        public bool CapacityExceeded { get; private set; }
        private bool open;

        public SampleTable(string[] columns, int capacity)
        {
            if (columns == null || columns.Length == 0) throw new ArgumentException("No columns.", nameof(columns));
            if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
            Columns = (string[])columns.Clone();
            Capacity = capacity;
            values = new double[columns.Length * capacity];
        }

        public int IndexOf(string column) { return Array.IndexOf(Columns, column); }

        // Returns false when the table is full; later Set calls are then ignored.
        public bool BeginRow()
        {
            if (Count == Capacity) { CapacityExceeded = true; open = false; return false; }
            int start = Count * Columns.Length;
            for (int i = 0; i < Columns.Length; i++) values[start + i] = double.NaN;
            open = true;
            return true;
        }

        public void Set(int column, double value)
        {
            if (!open || column < 0 || column >= Columns.Length) return;
            values[Count * Columns.Length + column] = value;
        }

        public void CommitRow()
        {
            if (!open) return;
            open = false;
            Count++;
        }

        public double Get(int row, int column)
        {
            if (row < 0 || row >= Count || column < 0 || column >= Columns.Length) return double.NaN;
            return values[row * Columns.Length + column];
        }

        public double[] Column(int column)
        {
            var result = new double[Count];
            for (int r = 0; r < Count; r++) result[r] = Get(r, column);
            return result;
        }

        // Mean, minimum and maximum of the present (non-NaN) values in a column.
        public bool Summarize(int column, out double mean, out double min, out double max, out int present)
        {
            mean = 0; min = double.PositiveInfinity; max = double.NegativeInfinity; present = 0;
            double sum = 0;
            for (int r = 0; r < Count; r++)
            {
                double v = Get(r, column);
                if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                sum += v; present++;
                if (v < min) min = v;
                if (v > max) max = v;
            }
            if (present == 0) { min = max = double.NaN; mean = double.NaN; return false; }
            mean = sum / present;
            return true;
        }
    }
}

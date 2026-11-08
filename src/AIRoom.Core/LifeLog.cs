using System;
using System.Collections.Generic;
using System.Globalization;

namespace AIRoom.Core
{
    public class LifeLogEntry
    {
        public DateTime At { get; set; }
        /// <summary>"auto" for what the framework recorded, "agent" for the agent's own notes.</summary>
        public string Kind { get; set; }
        public string Text { get; set; }
    }

    /// <summary>Short rolling record of the character's recent life. The room keeps it so a stateless agent run can pick up where it left off.</summary>
    public class LifeLog
    {
        private readonly List<LifeLogEntry> _entries = new List<LifeLogEntry>();
        private readonly int _capacity;

        public LifeLog(int capacity)
        {
            _capacity = capacity < 10 ? 10 : capacity;
        }

        public void Add(DateTime at, string kind, string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            _entries.Add(new LifeLogEntry { At = at, Kind = kind, Text = text.Trim() });
            while (_entries.Count > _capacity) _entries.RemoveAt(0);
        }

        public List<string> Recent(int count, DateTime now)
        {
            var result = new List<string>();
            int start = Math.Max(0, _entries.Count - Math.Max(0, count));
            for (int i = start; i < _entries.Count; i++)
            {
                var e = _entries[i];
                string stamp = e.At.Date == now.Date
                    ? e.At.ToString("HH:mm", CultureInfo.InvariantCulture)
                    : e.At.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
                result.Add(stamp + " " + e.Text);
            }
            return result;
        }

        public List<LifeLogEntry> All()
        {
            return new List<LifeLogEntry>(_entries);
        }

        public void Load(IEnumerable<LifeLogEntry> entries)
        {
            _entries.Clear();
            if (entries == null) return;
            foreach (var e in entries) _entries.Add(e);
            while (_entries.Count > _capacity) _entries.RemoveAt(0);
        }

        public int Count => _entries.Count;
    }
}

using System;
using System.Windows.Forms;

namespace PersonalHub.Core {
    internal sealed class HotkeyEntry {
        public string Category { get; private set; }
        public string Combo { get; private set; }
        public string Description { get; private set; }

        public HotkeyEntry(string category, string combo, string description) {
            Category = category;
            Combo = combo;
            Description = description;
        }
    }

    internal interface ITrayModule : IDisposable {
        string Name { get; }
        event Action StatusChanged;
        void Start();
        ToolStripItem[] BuildMenuItems();
        HotkeyEntry[] GetHotkeyEntries();
        string GetStatusText();
    }
}

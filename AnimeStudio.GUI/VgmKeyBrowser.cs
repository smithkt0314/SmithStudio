using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AnimeStudio.GUI
{
    internal sealed class VgmKeyBrowser : Form
    {
        private readonly TextBox search = new() { Width = 380, PlaceholderText = "Search game, key, format or source…", AccessibleName = "Search vgmstream keys" };
        private readonly ComboBox format = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
        private readonly ListView list = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, VirtualMode = true, AccessibleName = "vgmstream key list" };
        private readonly TextBox detail = new() { Dock = DockStyle.Bottom, Multiline = true, ReadOnly = true, Height = 120, ScrollBars = ScrollBars.Vertical };
        private readonly Label count = StudioUi.Label("");
        private readonly Button apply = new() { Text = "Use as USM key", AutoSize = true, Enabled = false };
        private readonly System.Windows.Forms.Timer debounce = new() { Interval = 140 };
        private readonly IReadOnlyList<VgmKeyEntry> entries;
        private VgmKeyEntry[] rows = Array.Empty<VgmKeyEntry>();
        public event Action<ulong> UseKey;
        public VgmKeyBrowser()
        {
            Text = "vgmstream key library"; StartPosition = FormStartPosition.CenterParent;
            Size = new Size(1100, 720); MinimumSize = new Size(780, 480);
            entries = VgmKeyCatalog.Load(Path.Combine(AppContext.BaseDirectory, "vgmstream", "keys"));
            var copy = new Button { Text = "Copy key", AutoSize = true };
            var copyRow = new Button { Text = "Copy entry", AutoSize = true };
            format.Items.Add("All formats"); format.Items.AddRange(entries.Select(e => e.Format).Distinct().Order().Cast<object>().ToArray()); format.SelectedIndex = 0;
            var heading = StudioUi.Label("VGMSTREAM KEY LIBRARY", true);
            var top = StudioUi.Stack(DockStyle.Top, StudioUi.Row(heading, count), StudioUi.Row(search, format, copy, copyRow, apply));
            list.Columns.Add("Format", 90); list.Columns.Add("Game / notes", 400); list.Columns.Add("Key (hex / string)", 260);
            list.Columns.Add("Decimal", 165); list.Columns.Add("Source", 160);
            list.RetrieveVirtualItem += (_, e) =>
            {
                var row = rows[e.ItemIndex];
                e.Item = new ListViewItem(new[] { row.Format, row.Game, row.Key, row.Decimal, $"{row.Source}:{row.Line}" });
            };
            list.SelectedIndexChanged += (_, _) =>
            {
                var row = Selected;
                apply.Enabled = row?.Format == "HCA";
                detail.Text = row == null ? "" : $"{row.Game}\r\n{row.Format} · {row.Source}:{row.Line}\r\n{row.Declaration}\r\n{row.Parameters}\r\nHCA 키와 USM 키가 항상 같지는 않습니다. 선택한 영상에서 확인하세요.";
            };
            search.TextChanged += (_, _) => { debounce.Stop(); debounce.Start(); };
            debounce.Tick += (_, _) => { debounce.Stop(); Filter(); };
            format.SelectedIndexChanged += (_, _) => Filter();
            copy.Click += (_, _) => Copy(Selected?.Key);
            copyRow.Click += (_, _) => { if (Selected is { } row) Copy($"{row.Game}\t{row.Format}\t{row.Key}\t{row.Decimal}\t{row.Source}:{row.Line}\r\n{row.Declaration}"); };
            apply.Click += (_, _) => { if (Selected is { Format: "HCA", NumericKey: { } value }) { UseKey?.Invoke(value); Close(); } };
            list.KeyDown += (_, e) => { if (e.Control && e.KeyCode == Keys.C) { Copy(Selected?.Key); e.SuppressKeyPress = true; } };
            Controls.Add(list); Controls.Add(detail); Controls.Add(top); StudioUi.Apply(this); detail.Font = StudioUi.Monospace;
            Shown += (_, _) => search.Focus(); Filter();
        }
        private VgmKeyEntry Selected => list.SelectedIndices.Count == 0 ? null : rows[list.SelectedIndices[0]];
        private void Filter()
        {
            list.VirtualListSize = 0;
            rows = VgmKeyCatalog.Search(entries, search.Text, format.SelectedIndex > 0 ? format.Text : null).ToArray();
            list.VirtualListSize = rows.Length; list.Invalidate();
            count.Text = $"{rows.Length:N0} / {entries.Count:N0} keys"; detail.Clear(); apply.Enabled = false;
        }
        private void Copy(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            try { Clipboard.SetText(text); }
            catch (ExternalException) { count.Text = "Clipboard busy. Try again."; }
        }
        protected override void Dispose(bool disposing)
        { if (disposing) debounce.Dispose(); base.Dispose(disposing); }
    }
}

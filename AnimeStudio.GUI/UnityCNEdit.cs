using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using OpenTK.Windowing.GraphicsLibraryFramework;

namespace AnimeStudio.GUI
{
    public partial class UnityCNEdit : Form
    {
        public UnityCNEdit()
        {
            InitializeComponent();

            updateDisplay();
        }

        private void updateDisplay()
        {
            dataGridView1.Rows.Clear();
            var keys = UnityCNManager.GetKeys();

            for (int i = 0; i < keys.Count; i++)
            {
                var key = keys[i];
                var rowIdx = dataGridView1.Rows.Add();

                dataGridView1.Rows[rowIdx].Cells[0].Value = key[0];
                dataGridView1.Rows[rowIdx].Cells[1].Value = key[1];
                dataGridView1.Rows[rowIdx].Cells[2].Value = key[2];
            }
        }

        private void saveBtn_Click(object sender, EventArgs e)
        {
            var keys = new List<List<string>>();

            foreach (DataGridViewRow row in dataGridView1.Rows)
            {
                if (row.IsNewRow) continue;

                var entry = new List<string>
                {
                    row.Cells[0].Value?.ToString() ?? "",
                    row.Cells[1].Value?.ToString() ?? "",
                    row.Cells[2].Value?.ToString() ?? ""
                };

                keys.Add(entry);
            }

            Logger.Info("[UnityCN] Saved keys !!");

            UnityCNManager.SetKeys(keys);
            GameManager.ReloadGames();
            DialogResult = DialogResult.OK;
            this.Close();
        }

        private void resetBtn_Click(object sender, EventArgs e)
        {
            var keys = UnityCNManager.GetDefaultKeys();
            UnityCNManager.SetKeys(keys);
            updateDisplay();
        }

        private void recoverBtn_Click(object sender, EventArgs e)
        {
            using var dialog = new UnityCNRecoverDialog();
            if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Recovered?.Found != true) return;
            AddRecoveredKey(dialog.Recovered, dialog.SuggestedName);
        }

        internal int AddRecoveredKey(UnityCNKeyRecoveryResult recovered, string suggestedName)
        {
            var hex = recovered.HexKey;
            foreach (DataGridViewRow existing in dataGridView1.Rows)
            {
                if (existing.IsNewRow) continue;
                if (!string.Equals(existing.Cells[2].Value?.ToString()?.Trim(), hex, StringComparison.OrdinalIgnoreCase)) continue;
                dataGridView1.ClearSelection();
                existing.Selected = true;
                dataGridView1.CurrentCell = existing.Cells[2];
                return existing.Index;
            }

            var id = "Recovered_" + hex[..8];
            var suffix = 2;
            while (FindRowById(id) != null) id = "Recovered_" + hex[..8] + "_" + suffix++;
            var name = string.IsNullOrWhiteSpace(suggestedName) ? "Recovered UnityCN key" : suggestedName + " (recovered)";
            var index = dataGridView1.Rows.Add(id, name, hex);
            dataGridView1.ClearSelection();
            dataGridView1.Rows[index].Selected = true;
            dataGridView1.CurrentCell = dataGridView1.Rows[index].Cells[1];
            dataGridView1.FirstDisplayedScrollingRowIndex = index;
            return index;
        }

        private DataGridViewRow FindRowById(string id)
        {
            foreach (DataGridViewRow row in dataGridView1.Rows)
            {
                if (!row.IsNewRow && string.Equals(row.Cells[0].Value?.ToString(), id, StringComparison.Ordinal)) return row;
            }
            return null;
        }
    }
}

using System.Drawing;
using System.Windows.Forms;

namespace AnimeStudio.GUI
{
    partial class GameSelector
    {
        private System.ComponentModel.IContainer components;
        private ComboBox gameTypeCombo, gameCombo, hoyoCombo;
        private TextBox customKeyText, searchText;
        private Button confirmBtn, cancelBtn;
        private TableLayoutPanel versionPanel, keyPanel;
        private Label selectionTitle, selectionHint, resultLabel, keyHint;

        protected override void Dispose(bool disposing)
        {
            if (disposing) components?.Dispose();
            base.Dispose(disposing);
        }

        private void InitializeComponent()
        {
            components = new System.ComponentModel.Container();
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = StudioUi.Body;
            Text = "Select game profile";
            Name = "GameSelector";
            Icon = (Icon)new System.ComponentModel.ComponentResourceManager(typeof(GameSelector)).GetObject("$this.Icon");
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = MaximizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(600, 590);
            MinimumSize = new Size(480, 460);

            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3,
                Padding = new Padding(24, 20, 24, 18)
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var heading = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Margin = new Padding(0, 0, 0, 18) };
            heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            heading.Controls.Add(new Label { Text = "Choose your game", AutoSize = true, Font = StudioUi.Title, Margin = Padding.Empty });
            heading.Controls.Add(new Label { Text = "Find a game, then choose its version or region.", AutoSize = true,
                Dock = DockStyle.Top, Margin = new Padding(0, 6, 0, 0) });
            layout.Controls.Add(heading, 0, 0);

            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty, Padding = new Padding(0, 0, 8, 0) };
            var fields = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Margin = Padding.Empty };
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            gameTypeCombo = Picker("gameTypeCombo", "Category");
            gameTypeCombo.Items.AddRange(["All games", "HoYoverse", "Game-specific profiles", "Standard Unity / custom key"]);
            searchText = new TextBox { Name = "searchText", Dock = DockStyle.Top, PlaceholderText = "Search game name…", AccessibleName = "Search game profiles", TabIndex = 0 };
            gameCombo = Picker("gameCombo", "Game profile");
            hoyoCombo = Picker("hoyoCombo", "Version / variant");
            customKeyText = new TextBox { Name = "customKeyText", Dock = DockStyle.Top, AccessibleName = "Custom UnityCN key", TabIndex = 0 };
            fields.Controls.Add(Field("Category", gameTypeCombo, 0));
            fields.Controls.Add(Field("Find a game", searchText, 1));
            var gameField = Field("Game profile", gameCombo, 2);
            resultLabel = new Label { AutoSize = true, Dock = DockStyle.Top, Margin = new Padding(0, 5, 0, 0) };
            gameField.Controls.Add(resultLabel);
            fields.Controls.Add(gameField);
            versionPanel = Field("Version / variant", hoyoCombo, 3);
            fields.Controls.Add(versionPanel);
            keyPanel = Field("Custom UnityCN key", customKeyText, 4);
            keyHint = new Label { Text = "Hexadecimal key · 32, 48 or 64 characters (0–9, A–F).", AutoSize = true,
                Dock = DockStyle.Top, Margin = new Padding(0, 5, 0, 0) };
            keyPanel.Controls.Add(keyHint);
            fields.Controls.Add(keyPanel);
            var summary = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1,
                Padding = new Padding(14, 12, 14, 12), Margin = new Padding(0, 2, 0, 10) };
            summary.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            summary.Controls.Add(new Label { Text = "SELECTED PROFILE", AutoSize = true, Margin = Padding.Empty });
            selectionTitle = new Label { AutoSize = true, Dock = DockStyle.Top, Margin = new Padding(0, 6, 0, 0) };
            selectionHint = new Label { AutoSize = true, Dock = DockStyle.Top, Margin = new Padding(0, 5, 0, 0) };
            summary.Controls.Add(selectionTitle); summary.Controls.Add(selectionHint);
            fields.Controls.Add(summary);
            scroll.Controls.Add(fields);
            layout.Controls.Add(scroll, 0, 1);

            cancelBtn = new Button { Text = "Cancel", Name = "cancelBtn", AutoSize = true, DialogResult = DialogResult.Cancel, TabIndex = 1 };
            confirmBtn = new Button { Text = "Use profile", Name = "confirmBtn", AutoSize = true, TabIndex = 0 };
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false, Padding = new Padding(0, 12, 0, 0), Margin = Padding.Empty, TabIndex = 1 };
            actions.Controls.Add(confirmBtn); actions.Controls.Add(cancelBtn);
            layout.Controls.Add(actions, 0, 2);
            Controls.Add(layout);
            AcceptButton = confirmBtn; CancelButton = cancelBtn;
            StudioUi.Apply(this);
            foreach (Control field in fields.Controls)
                if (field is TableLayoutPanel table && table.Controls.Count > 0 && table.Controls[0] is Label label)
                { label.Font = StudioUi.Strong; label.ForeColor = StudioUi.Text; }
            heading.Controls[0].Font = StudioUi.Title; heading.Controls[0].ForeColor = StudioUi.Text;
            selectionTitle.Font = StudioUi.Strong; selectionTitle.ForeColor = StudioUi.Text;
            summary.BackColor = StudioUi.Background;
            foreach (Control child in summary.Controls) child.BackColor = StudioUi.Background;
            customKeyText.Font = StudioUi.Monospace;
            StudioUi.Button(confirmBtn, primary: true);
            confirmBtn.MinimumSize = cancelBtn.MinimumSize = new Size(110, 36);
            versionPanel.Visible = keyPanel.Visible = false;
            gameTypeCombo.SelectedIndexChanged += gameTypeCombo_SelectedIndexChanged;
            gameCombo.SelectedIndexChanged += gameCombo_SelectedIndexChanged;
            hoyoCombo.SelectedIndexChanged += hoyoCombo_SelectedIndexChanged;
            searchText.TextChanged += (_, _) => RefreshGames();
            customKeyText.TextChanged += (_, _) => UpdateSelection();
            confirmBtn.Click += confirmBtn_Click;
            Shown += (_, _) =>
            {
                var work = Screen.FromControl(this).WorkingArea;
                MinimumSize = new Size(System.Math.Min(MinimumSize.Width, work.Width - 24), System.Math.Min(MinimumSize.Height, work.Height - 24));
                Size = new Size(System.Math.Min(Width, work.Width - 32), System.Math.Min(Height, work.Height - 48));
                var center = Owner?.Bounds ?? work;
                Location = new Point(System.Math.Clamp(center.Left + (center.Width - Width) / 2, work.Left, work.Right - Width),
                    System.Math.Clamp(center.Top + (center.Height - Height) / 2, work.Top, work.Bottom - Height));
                searchText.Focus();
            };
            ResumeLayout(true);
        }

        private static ComboBox Picker(string name, string accessibleName) => new()
        {
            Name = name, AccessibleName = accessibleName, Dock = DockStyle.Top,
            DropDownStyle = ComboBoxStyle.DropDownList, IntegralHeight = false, DropDownHeight = 280,
            TabIndex = 0
        };

        private static TableLayoutPanel Field(string title, Control input, int tabIndex)
        {
            var field = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1,
                Margin = new Padding(0, 0, 0, 14), TabIndex = tabIndex };
            field.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            field.Controls.Add(new Label { Text = title, AutoSize = true, Font = StudioUi.Strong,
                Margin = new Padding(0, 0, 0, 6) });
            field.Controls.Add(input);
            return field;
        }
    }
}

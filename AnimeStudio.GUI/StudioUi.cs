using System;
using System.Drawing;
using System.Windows.Forms;

namespace AnimeStudio.GUI
{
    using Color = System.Drawing.Color;
    using Font = System.Drawing.Font;
    // Shared, application-lifetime resources; never allocate fonts in a preview frame.
    internal static class StudioUi
    {
        internal static readonly Font Body = new("Segoe UI", 9f);
        internal static readonly Font Strong = new("Segoe UI", 9f, FontStyle.Bold);
        internal static readonly Font Title = new("Segoe UI", 15f, FontStyle.Bold);
        internal static readonly Font Monospace = new("Consolas", 9f);
        internal static bool Dark { get; set; }
        internal static Color Surface => Dark ? Color.FromArgb(37, 37, 48) : Color.White;
        internal static Color Background => Dark ? Color.FromArgb(43, 44, 54) : Color.FromArgb(241, 244, 249);
        internal static Color Text => Dark ? Color.FromArgb(225, 225, 230) : Color.FromArgb(30, 42, 60);
        internal static Color Muted => Dark ? Color.FromArgb(161, 161, 175) : Color.FromArgb(103, 119, 140);
        internal static Color Border => Dark ? Color.FromArgb(65, 66, 80) : Color.FromArgb(218, 225, 236);
        internal static Color Accent => Dark ? Color.FromArgb(159, 145, 204) : Color.FromArgb(51, 104, 218);
        internal static Color Hover => Dark ? Color.FromArgb(57, 56, 71) : Color.FromArgb(234, 241, 255);
        internal static Color Input => Dark ? Color.FromArgb(34, 34, 44) : Color.White;
        internal static Color Raised => Dark ? Color.FromArgb(43, 44, 54) : Color.White;
        internal static Color Selection => Dark ? Color.FromArgb(65, 62, 84) : Color.FromArgb(217, 232, 255);
        internal static Color Primary => Dark ? Color.FromArgb(81, 71, 110) : Color.FromArgb(51, 104, 218);
        internal static Color Canvas => Dark ? Color.FromArgb(37, 37, 48) : Color.FromArgb(28, 33, 43);

        internal static Label Label(string text, bool strong = false) => new()
        {
            Text = text, AutoSize = true, Font = strong ? Strong : Body,
            ForeColor = strong ? Text : Muted, Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 7, 8, 7)
        };

        internal static FlowLayoutPanel Row(params Control[] controls)
        {
            var row = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = false, Height = 36, WrapContents = true,
                Padding = new Padding(8, 2, 6, 2), BackColor = Surface, Margin = Padding.Empty };
            row.Controls.AddRange(controls);
            // Docked AutoSize flow panels otherwise measure an unconstrained single row.
            // Measure with the available width so wrapped actions remain reachable.
            row.Layout += (_, _) =>
            {
                if (row.Dock == DockStyle.None || row.Width <= row.Padding.Horizontal) return;
                var height = row.GetPreferredSize(new Size(row.ClientSize.Width, 0)).Height;
                if (row.Height != height) row.Height = height;
            };
            return row;
        }

        internal static Panel Stack(DockStyle dock, params Control[] rows)
        {
            var stack = new Panel { Dock = dock, Height = 200, Padding = new Padding(0, 4, 0, 4), BackColor = Surface };
            foreach (var row in rows) { row.Dock = DockStyle.None; row.Anchor = AnchorStyles.Top | AnchorStyles.Left; }
            stack.Controls.AddRange(rows);
            var arranging = false;
            stack.Layout += (_, _) =>
            {
                if (arranging || stack.ClientSize.Width <= stack.Padding.Horizontal) return;
                arranging = true;
                try
                {
                    var width = stack.ClientSize.Width - stack.Padding.Horizontal;
                    var top = stack.Padding.Top;
                    foreach (var row in rows)
                    {
                        if (row is Label label) label.MaximumSize = new Size(width, 0);
                        row.SetBounds(stack.Padding.Left, top, width, row.Height);
                        if (row is FlowLayoutPanel) row.Height = row.GetPreferredSize(new Size(width, 0)).Height;
                        top += row.Height;
                    }
                    var height = top + stack.Padding.Bottom;
                    if (stack.Height != height) stack.Height = height;
                }
                finally { arranging = false; }
            };
            foreach (var row in rows)
            {
                row.SizeChanged += (_, _) => { if (!arranging) stack.PerformLayout(); };
                row.TextChanged += (_, _) => { if (!arranging) stack.PerformLayout(); };
            }
            return stack;
        }

        internal static TableLayoutPanel WorkspaceHeader(Control identity, Control actions)
        {
            var header = new TableLayoutPanel { Name = "workspaceHeader", Dock = DockStyle.Top,
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(0, 54),
                ColumnCount = 2, RowCount = 1, Padding = new Padding(10, 7, 8, 5), BackColor = Background };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            identity.MinimumSize = new Size(130, 42);
            identity.AutoSize = true; identity.Dock = DockStyle.Fill;
            actions.Dock = DockStyle.Fill; actions.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            header.Controls.Add(identity, 0, 0); header.Controls.Add(actions, 1, 0);
            return header;
        }

        internal static void Button(Button button, bool primary = false)
        {
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = primary ? 0 : 1;
            button.FlatAppearance.BorderColor = Border;
            button.FlatAppearance.MouseOverBackColor = primary ? (Dark ? Color.FromArgb(102, 87, 139) : Color.FromArgb(65, 119, 234)) : Hover;
            button.FlatAppearance.MouseDownBackColor = primary ? (Dark ? Color.FromArgb(67, 57, 94) : Color.FromArgb(35, 82, 183)) : Border;
            button.UseVisualStyleBackColor = false;
            button.BackColor = primary ? Primary : Raised;
            button.ForeColor = primary ? Color.White : Text;
            button.Font = primary ? Strong : Body;
            button.Padding = new Padding(8, 2, 8, 2);
            button.MinimumSize = new Size(0, 27);
            button.Margin = new Padding(0, 2, 6, 2);
            button.Cursor = Cursors.Hand;
            if (primary)
            {
                void SetState()
                {
                    button.BackColor = button.Enabled ? Primary : Background;
                    button.ForeColor = button.Enabled ? Color.White : Muted;
                }
                button.EnabledChanged += (_, _) => SetState();
                SetState();
            }
        }

        internal static void Apply(Control root)
        {
            root.Font = Body;
            root.ForeColor = Text;
            if (root is not OpenTK.GLControl.GLControl) root.BackColor = Surface;
            switch (root)
            {
                case Button button: Button(button); break;
                case TextBox box:
                    box.BorderStyle = BorderStyle.FixedSingle; box.BackColor = Input; break;
                case RichTextBox rich:
                    rich.BorderStyle = BorderStyle.FixedSingle; rich.BackColor = Input; break;
                case ComboBox combo:
                    combo.FlatStyle = FlatStyle.Flat; combo.BackColor = Input; combo.Margin = new Padding(0, 5, 8, 3); break;
                case NumericUpDown number:
                    number.BorderStyle = BorderStyle.FixedSingle; number.BackColor = Input; number.Margin = new Padding(0, 5, 8, 3); break;
                case TreeView tree:
                    tree.BorderStyle = BorderStyle.None; tree.BackColor = Input; tree.LineColor = Border; break;
                case SplitContainer split:
                    split.BackColor = Background; break;
                case Splitter splitter:
                    splitter.BackColor = Border; break;
                case CheckBox check: check.Margin = new Padding(0, 8, 12, 4); break;
                case Label label: label.ForeColor = Muted; break;
                case ListView list: StyleList(list); break;
                case ToolStrip strip:
                    strip.Renderer = new ToolStripProfessionalRenderer(new MenuColors());
                    strip.Padding = new Padding(8, 3, 8, 3);
                    StyleMenuItems(strip); break;
            }
            foreach (Control child in root.Controls) Apply(child);
        }

        private static void StyleMenuItems(ToolStrip strip)
        {
            strip.BackColor = Surface; strip.ForeColor = Text;
            foreach (ToolStripItem item in strip.Items)
            {
                item.BackColor = Surface; item.ForeColor = Text; item.Font = Body;
                if (item is ToolStripTextBox box) { box.BackColor = Input; box.ForeColor = Text; }
                if (item is ToolStripMenuItem menu && menu.HasDropDownItems)
                {
                    menu.DropDown.Renderer = strip.Renderer;
                    StyleMenuItems(menu.DropDown);
                }
            }
        }

        private static void StyleList(ListView list)
        {
            list.BorderStyle = BorderStyle.None; list.GridLines = false;
            list.OwnerDraw = true;
            list.DrawColumnHeader += (_, e) =>
            {
                using var brush = new SolidBrush(Background);
                e.Graphics.FillRectangle(brush, e.Bounds);
                TextRenderer.DrawText(e.Graphics, e.Header.Text, Strong,
                    new Rectangle(e.Bounds.X + 10, e.Bounds.Y, Math.Max(0, e.Bounds.Width - 14), e.Bounds.Height),
                    Muted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                using var pen = new Pen(Border);
                e.Graphics.DrawLine(pen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            };
            list.DrawItem += (_, e) =>
            {
                if (!Dark || list.CheckBoxes || list.View != View.Details) { e.DrawDefault = true; return; }
                using var brush = new SolidBrush(e.Item.Selected ? Selection : e.ItemIndex % 2 == 0 ? Surface : Color.FromArgb(40, 40, 51));
                e.Graphics.FillRectangle(brush, e.Bounds);
            };
            list.DrawSubItem += (_, e) =>
            {
                if (!Dark || list.CheckBoxes) { e.DrawDefault = true; return; }
                TextRenderer.DrawText(e.Graphics, e.SubItem.Text, Body,
                    new Rectangle(e.Bounds.X + 10, e.Bounds.Y, Math.Max(0, e.Bounds.Width - 14), e.Bounds.Height),
                    Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                if (e.Item.Selected && e.ColumnIndex == 0)
                {
                    using var marker = new SolidBrush(Accent);
                    e.Graphics.FillRectangle(marker, e.Bounds.X, e.Bounds.Y + 4, 2, Math.Max(0, e.Bounds.Height - 8));
                }
            };
            // A single empty image sets native row height without allocating per asset.
            var spacing = new ImageList { ImageSize = new Size(1, 27), ColorDepth = ColorDepth.Depth32Bit };
            var columnWidths = new int[list.Columns.Count];
            for (int i = 0; i < columnWidths.Length; i++) columnWidths[i] = list.Columns[i].Width;
            list.SmallImageList = spacing;
            list.HandleCreated += (_, _) =>
            {
                var scale = list.DeviceDpi / 96f;
                spacing.ImageSize = new Size(1, Math.Clamp((int)(27 * scale), 1, 256));
                for (int i = 0; i < Math.Min(columnWidths.Length, list.Columns.Count); i++) list.Columns[i].Width = (int)(columnWidths[i] * scale);
            };
            list.Disposed += (_, _) => spacing.Dispose();
        }

        private sealed class MenuColors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground => Surface;
            public override Color ImageMarginGradientBegin => Surface;
            public override Color ImageMarginGradientMiddle => Surface;
            public override Color ImageMarginGradientEnd => Surface;
            public override Color MenuItemSelected => Hover;
            public override Color MenuItemSelectedGradientBegin => Hover;
            public override Color MenuItemSelectedGradientEnd => Hover;
            public override Color MenuItemPressedGradientBegin => Hover;
            public override Color MenuItemPressedGradientEnd => Hover;
            public override Color MenuBorder => Border;
            public override Color MenuItemBorder => Border;
            public override Color CheckBackground => Selection;
            public override Color CheckSelectedBackground => Selection;
            public override Color CheckPressedBackground => Selection;
            public override Color SeparatorDark => Border;
            public override Color SeparatorLight => Surface;
        }
    }
}

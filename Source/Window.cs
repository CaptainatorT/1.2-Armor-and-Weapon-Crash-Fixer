// Part of 1.2 Armor and Weapon Crash Fixer, Copyright (C) 2026 SerenWorks. GNU General Public License, version 3 or later, see LICENSE.txt.
//
// The window: a place to drop mods on, the list of what was found, and the button that saves the corrected copies.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace MeshFixer
{
    class Window : Form
    {
        static readonly Color Line = Shade(150, 160, 172), Faint = Shade(90, 98, 108), Good = Shade(20, 110, 50), Bad = Shade(178, 60, 0);

        /// <summary>Whoever has set Windows to high contrast gets the colors of Windows.</summary>
        static Color Shade(int r, int g, int b) { return SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(r, g, b); }

        readonly Worker worker = new Worker();
        readonly Timer timer = new Timer { Interval = 100 };
        readonly ListView list = new SteadyList();
        readonly TextBox detail = new TextBox(), folder = new TextBox();
        readonly Button installed, save, open;
        readonly Label status = new Label();
        readonly DropArea drop = new DropArea();
        int shown = -1;

        public Window(string[] paths)
        {
            SuspendLayout();
            Text = Program.Name;
            using (Stream icon = typeof(Window).Assembly.GetManifestResourceStream("icon.ico")) Icon = new Icon(icon);
            Font = SystemFonts.MessageBoxFont;
            BackColor = SystemColors.Window;
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(780, 600);
            MinimumSize = new Size(620, 480);
            StartPosition = FormStartPosition.CenterScreen;

            // what to check
            var title = new Label { Text = "Drop Mods Here", AutoSize = true, Font = new Font(Font.FontFamily, Font.Size * 1.5f), Anchor = AnchorStyles.None };
            var hint = new Label { Text = "Downloaded files (.zip, .7z, .rar) or folders", AutoSize = true, ForeColor = Faint, Anchor = AnchorStyles.None, Margin = new Padding(3, 2, 3, 8) };
            var buttons = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Anchor = AnchorStyles.None, Margin = Padding.Empty };
            buttons.Controls.Add(Press("Choose &Files", ChooseFiles));
            buttons.Controls.Add(Press("Choose Fol&der", ChooseFolder));
            buttons.Controls.Add(installed = Press("Check &Installed Mods", CheckInstalled));
            var center = Rows(title, hint, buttons);
            center.Anchor = AnchorStyles.None;
            drop.Controls.Add(center);
            drop.Dock = DockStyle.Fill;
            drop.Margin = new Padding(0, 0, 0, 10);

            // what was found
            list.View = View.Details;
            list.FullRowSelect = true;
            list.HideSelection = false;
            list.MultiSelect = false;
            list.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            list.BorderStyle = BorderStyle.FixedSingle;
            list.Columns.Add("Mod", 520);
            list.Columns.Add("Result", 190);
            list.AccessibleName = "Mods";
            list.Dock = DockStyle.Fill;
            list.Margin = new Padding(0, 0, 0, 6);
            list.SelectedIndexChanged += delegate { ShowDetail(); };
            list.Resize += delegate { FitColumns(); };

            detail.Multiline = true;
            detail.ReadOnly = true;
            detail.BackColor = SystemColors.Window;
            detail.BorderStyle = BorderStyle.FixedSingle;
            detail.AccessibleName = "Details";
            detail.Dock = DockStyle.Fill;
            detail.Margin = new Padding(0, 0, 0, 10);
            detail.SizeChanged += delegate { FitScrollBar(); };

            // where the copies go
            folder.ReadOnly = true;
            folder.BackColor = SystemColors.Window;
            folder.Text = DefaultFolder();
            folder.AccessibleName = "Save to";
            folder.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            save = Press("&Save Fixed Copies", delegate { worker.Save(folder.Text); });
            save.Font = new Font(Font, FontStyle.Bold);
            open = Press("&Open Folder", OpenFolder);
            var last = new TableLayoutPanel { ColumnCount = 5, RowCount = 1, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 8) };
            foreach (Control c in new Control[] { new Label { Text = "Save to", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 6, 0) }, folder, Press("&Change", ChangeFolder), open, save })
            {
                last.ColumnStyles.Add(c == folder ? new ColumnStyle(SizeType.Percent, 100) : new ColumnStyle(SizeType.AutoSize));
                last.Controls.Add(c);
            }

            status.AutoSize = true;
            status.Anchor = AnchorStyles.Left | AnchorStyles.Top;
            status.ForeColor = Faint;
            status.Margin = new Padding(0, 0, 10, 0);
            var bottom = new TableLayoutPanel { ColumnCount = 3, RowCount = 1, AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty };
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bottom.Controls.Add(status);
            bottom.Controls.Add(Link("Copy Details", delegate { Clipboard.SetText(Report()); }));
            bottom.Controls.Add(Link("About", delegate { MessageBox.Show(this, Program.About, "About " + Program.Name); }));

            var all = new TableLayoutPanel { ColumnCount = 1, RowCount = 5, Dock = DockStyle.Fill, Padding = new Padding(12) };
            all.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            all.RowStyles.Add(new RowStyle(SizeType.Absolute, 126));
            all.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            all.RowStyles.Add(new RowStyle(SizeType.Absolute, 112));
            all.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            all.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            foreach (Control c in new Control[] { drop, list, detail, last, bottom }) all.Controls.Add(c);
            Controls.Add(all);
            ResumeLayout(true);
            TakeDrops(this);

            timer.Tick += delegate { Refill(); };
            timer.Start();
            Refill();
            if (paths.Length > 0) worker.Add(paths);
        }

        static Button Press(string text, EventHandler click)
        {
            var b = new Button { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(8, 3, 8, 3), Margin = new Padding(3), Anchor = AnchorStyles.None, UseVisualStyleBackColor = true };
            b.Click += click;
            return b;
        }

        static LinkLabel Link(string text, EventHandler click)
        {
            var l = new LinkLabel { Text = text, AutoSize = true, Margin = new Padding(8, 0, 0, 0) };
            l.LinkClicked += delegate { click(l, EventArgs.Empty); };
            return l;
        }

        static TableLayoutPanel Rows(params Control[] controls)
        {
            var t = new TableLayoutPanel { ColumnCount = 1, RowCount = controls.Length, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
            foreach (Control c in controls) t.Controls.Add(c);
            return t;
        }

        static string DefaultFolder()
        {
            string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            return Path.Combine(documents.Length > 0 ? documents : Path.GetDirectoryName(Application.ExecutablePath), "Fixed Mods");
        }

        // ------------------------------------------------------------------ showing what the worker has done

        void Refill()
        {
            FitColumns();                                   // here, because the scroll bar comes and goes with the entries
            int version = worker.Version;
            save.Enabled = worker.Fits && !worker.Busy && worker.Entries.Any(e => e.Fixable);
            if (version == shown) return;
            shown = version;

            List<Entry> entries = worker.Entries;
            Entry chosen = Chosen;
            list.BeginUpdate();
            for (int i = 0; i < entries.Count; i++)
            {
                Entry e = entries[i];
                if (i == list.Items.Count) list.Items.Add(new ListViewItem(new[] { "", "" }) { UseItemStyleForSubItems = false });
                ListViewItem item = list.Items[i];
                item.Tag = e;
                Put(item.SubItems[0], e.Name, SystemColors.WindowText);
                Put(item.SubItems[1], e.Short, e.Tone == Tone.Bad ? Bad : e.Tone == Tone.Good ? Good : Faint);
                if (e == chosen && !item.Selected) item.Selected = true;
            }
            while (list.Items.Count > entries.Count) list.Items.RemoveAt(list.Items.Count - 1);
            if (list.Items.Count > 0 && list.SelectedItems.Count == 0) list.Items[0].Selected = true;
            list.EndUpdate();
            ShowDetail();

            installed.Enabled = worker.Looked;
            open.Enabled = Directory.Exists(folder.Text);
            string message = worker.Message;
            status.Text = message ?? GameStatus();
            status.ForeColor = message != null || !worker.Fits ? Bad : Faint;
        }

        static void Put(ListViewItem.ListViewSubItem s, string text, Color color)
        {
            if (s.Text != text) s.Text = text;
            if (s.ForeColor != color) s.ForeColor = color;
        }

        Entry Chosen { get { return list.SelectedItems.Count == 0 ? null : (Entry)list.SelectedItems[0].Tag; } }

        void ShowDetail()
        {
            Entry e = Chosen;
            string text = e == null ? "" : e.Detail;
            if (detail.Text == text) return;
            detail.Text = text;
            FitScrollBar();
        }

        void FitScrollBar()
        {
            var room = new Size(detail.ClientSize.Width - SystemInformation.VerticalScrollBarWidth, int.MaxValue);
            int height = TextRenderer.MeasureText(detail.Text, detail.Font, room, TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl).Height;
            ScrollBars bars = height > detail.ClientSize.Height ? ScrollBars.Vertical : ScrollBars.None;
            if (detail.ScrollBars != bars) detail.ScrollBars = bars;
        }

        void FitColumns()
        {
            int second = TextRenderer.MeasureText("Blueprints Not Checked", list.Font).Width * 5 / 4, first = list.ClientSize.Width - second;
            if (first < 100) return;
            if (list.Columns[1].Width != second) list.Columns[1].Width = second;
            if (list.Columns[0].Width != first) list.Columns[0].Width = first;
        }

        string GameStatus()
        {
            if (!worker.Looked) return "Looking for the game";
            if (worker.Paks == null) return "The game was not found. Fixed copies are for patch 1.2 and later.";
            switch (worker.Match)
            {
                case Match.Same: return "Game found. It has patch 1.2 or later.";
                case Match.Older: return "This game is from before patch 1.2. Old mods work in it as they are, so no copies are saved.";
                case Match.Different: return "A later patch has changed the game's meshes again. This program does not know them yet, so no copies are saved.";
                default: return "Game found, but its version could not be checked. Fixed copies are for patch 1.2 and later.";
            }
        }

        string Report()
        {
            var s = new StringBuilder();
            s.AppendLine(Program.Name + " v" + Program.Version).AppendLine(GameStatus());
            if (worker.Message != null) s.AppendLine(worker.Message);
            foreach (Entry e in worker.Entries) s.AppendLine().AppendLine(e.Name + ": " + e.Short).AppendLine(e.Detail).Append(e.Technical);
            return s.ToString();
        }

        // ------------------------------------------------------------------ buttons

        void ChooseFiles(object sender, EventArgs a)
        {
            using (var d = new OpenFileDialog { Multiselect = true, Title = "Choose Mods", Filter = "Mods (*.zip;*.7z;*.rar;*.utoc)|*.zip;*.7z;*.rar;*.utoc|All files (*.*)|*.*" })
                if (d.ShowDialog(this) == DialogResult.OK) worker.Add(d.FileNames);
        }

        void ChooseFolder(object sender, EventArgs a)
        {
            string path = Ask("Choose the folder of a mod, or a folder of mods.", null, false);
            if (path != null) worker.Add(new[] { path });
        }

        void CheckInstalled(object sender, EventArgs a)
        {
            string path = null;
            if (worker.Paks == null)
            {
                path = Ask("The game was not found. Choose the folder it is installed in.", null, false);
                if (path == null) return;
            }
            worker.AddInstalled(path);
        }

        void ChangeFolder(object sender, EventArgs a)
        {
            string path = Ask("Choose where fixed copies are saved.", folder.Text, true);
            if (path == null) return;
            folder.Text = path;
            shown = -1;
        }

        void OpenFolder(object sender, EventArgs a)
        {
            Entry e = Chosen;
            string saved = e == null ? null : e.Saved;
            if (saved != null && File.Exists(saved)) Process.Start("explorer.exe", "/select,\"" + saved + "\"").Dispose();
            else if (Directory.Exists(folder.Text)) Process.Start("explorer.exe", "\"" + folder.Text + "\"").Dispose();
        }

        string Ask(string text, string start, bool create)
        {
            using (var d = new FolderBrowserDialog { Description = text, ShowNewFolderButton = create })
            {
                if (start != null && Directory.Exists(start)) d.SelectedPath = start;
                return d.ShowDialog(this) == DialogResult.OK ? d.SelectedPath : null;
            }
        }

        // ------------------------------------------------------------------ dropping, closing

        /// <summary>Mods can be dropped anywhere on the window.</summary>
        void TakeDrops(Control c)
        {
            c.AllowDrop = true;
            c.DragEnter += (s, a) =>
            {
                if (!a.Data.GetDataPresent(DataFormats.FileDrop)) return;
                a.Effect = DragDropEffects.Copy;
                drop.Over = true;
            };
            c.DragLeave += (s, a) => drop.Over = false;
            c.DragDrop += (s, a) =>
            {
                drop.Over = false;
                var paths = a.Data.GetData(DataFormats.FileDrop) as string[];
                if (paths != null) worker.Add(paths);
            };
            foreach (Control x in c.Controls) TakeDrops(x);
        }

        protected override void OnFormClosed(FormClosedEventArgs a)
        {
            timer.Stop();
            worker.Dispose();
            base.OnFormClosed(a);
        }

        sealed class SteadyList : ListView
        {
            public SteadyList() { DoubleBuffered = true; }
        }

        sealed class DropArea : Panel
        {
            bool over;

            public DropArea() { DoubleBuffered = ResizeRedraw = true; }

            public bool Over
            {
                set
                {
                    over = value;
                    if (!SystemInformation.HighContrast) BackColor = over ? Color.FromArgb(228, 238, 250) : Color.FromArgb(246, 248, 250);
                    Invalidate();
                }
            }

            protected override void OnHandleCreated(EventArgs a) { base.OnHandleCreated(a); Over = false; }

            protected override void OnLayout(LayoutEventArgs a)
            {
                base.OnLayout(a);
                foreach (Control c in Controls) c.Location = new Point((ClientSize.Width - c.Width) / 2, (ClientSize.Height - c.Height) / 2);
            }

            protected override void OnPaint(PaintEventArgs a)
            {
                base.OnPaint(a);
                using (var pen = new Pen(over ? SystemColors.Highlight : Line) { DashStyle = DashStyle.Dash })
                    a.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
            }
        }
    }
}

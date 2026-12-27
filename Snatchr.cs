using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        using (var instance = new System.Threading.Mutex(false, @"Local\Snatchr.Tray"))
        {
            if (!instance.WaitOne(0)) return;
            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new SnatchrWindow(args.Contains("--tray")));
            }
            finally { instance.ReleaseMutex(); }
        }
    }
}

internal static class FolderPicker
{
    private const uint PickFolders = 0x20, ForceFileSystem = 0x40, PathMustExist = 0x800;
    private const uint FileSystemPath = 0x80058000;

    public static string Select(IntPtr owner, string initialPath)
    {
        var dialog = (IFileDialog)Activator.CreateInstance(Type.GetTypeFromCLSID(
            new Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")));
        try
        {
            uint options;
            dialog.GetOptions(out options);
            dialog.SetOptions(options | PickFolders | ForceFileSystem | PathMustExist);
            dialog.SetTitle("Choose download folder");
            var shellItemId = typeof(IShellItem).GUID;
            IShellItem initialFolder;
            if (Directory.Exists(initialPath) &&
                SHCreateItemFromParsingName(initialPath, IntPtr.Zero, ref shellItemId, out initialFolder) >= 0)
            {
                try { dialog.SetFolder(initialFolder); }
                finally { Marshal.ReleaseComObject(initialFolder); }
            }
            int result = dialog.Show(owner);
            if (result == unchecked((int)0x800704C7)) return null;
            Marshal.ThrowExceptionForHR(result);
            IShellItem selected;
            dialog.GetResult(out selected);
            try
            {
                IntPtr path;
                selected.GetDisplayName(FileSystemPath, out path);
                try { return Marshal.PtrToStringUni(path); }
                finally { Marshal.FreeCoTaskMem(path); }
            }
            finally { Marshal.ReleaseComObject(selected); }
        }
        finally { Marshal.ReleaseComObject(dialog); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext,
        ref Guid interfaceId, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

    [ComImport, Guid("42F85136-DB7E-439C-85F1-E4075D135FC8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileDialog
    {
        [PreserveSig] int Show(IntPtr owner);
        // Unused methods retain their native vtable slots.
        void SetFileTypes();
        void SetFileTypeIndex();
        void GetFileTypeIndex();
        void Advise();
        void Unadvise();
        void SetOptions(uint options);
        void GetOptions(out uint options);
        void SetDefaultFolder();
        void SetFolder(IShellItem folder);
        void GetFolder();
        void GetCurrentSelection();
        void SetFileName();
        void GetFileName();
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
        void SetOkButtonLabel();
        void SetFileNameLabel();
        void GetResult(out IShellItem selection);
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler();
        void GetParent();
        void GetDisplayName(uint format, out IntPtr name);
    }
}

internal sealed class SnatchrWindow : Form
{
    private static readonly string Root = AppDomain.CurrentDomain.BaseDirectory;
    private static readonly string Tools = Path.Combine(Root, "tools");
    private static readonly string Settings = Path.Combine(Root, "settings.txt");
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    private readonly TextBox url = new TextBox { Dock = DockStyle.Fill };
    private readonly TextBox folder = new TextBox { Dock = DockStyle.Fill };
    private readonly Timer saveFolderDelay = new Timer { Interval = 600 };
    private bool finalizingReelTitles;
    private readonly FlowLayoutPanel quality = new FlowLayoutPanel
    {
        Dock = DockStyle.Fill, AutoScroll = true, WrapContents = true,
        AccessibleName = "Download format and resolution"
    };
    private Choice selectedChoice;
    private readonly Label sizeEstimate = new Label
    {
        Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleRight,
        ForeColor = Color.FromArgb(73, 88, 108)
    };
    private readonly Label queueHeading = FieldLabel("Queue");
    private readonly Button startSelected = new SoftButton { Symbol = ButtonSymbol.Download, HoverInk = Color.FromArgb(18, 108, 61), AccessibleName = "Download selected", Size = new Size(34, 32), Visible = false };
    private readonly Button removeSelected = new SoftButton { Symbol = ButtonSymbol.Remove, HoverInk = Color.FromArgb(171, 36, 47), AccessibleName = "Remove selected", Size = new Size(34, 32), Visible = false };
    private readonly Button cancelDownload = new SoftButton { Symbol = ButtonSymbol.Stop, AccessibleName = "Cancel download", Size = new Size(34, 32), Visible = false };
    private readonly Button openFolder = new SoftButton { Symbol = ButtonSymbol.Folder, AccessibleName = "Open download folder", Size = new Size(34, 32), Visible = false };
    private readonly HashSet<Download> running = new HashSet<Download>();
    private int maxDownloads = 5;
    private readonly Button clearDone = new SoftButton { Text = "Clear completed", AutoSize = true, Enabled = false };
    private readonly Button removeHistory = new SoftButton { Text = "Remove", AutoSize = true, Visible = false };
    private readonly Label downloadsHeading = FieldLabel("Downloads");
    private readonly Button download = new SoftButton { Text = "Download", Symbol = ButtonSymbol.Download, AutoSize = true, Enabled = false };
    private readonly Label source = new Label { Dock = DockStyle.Fill, AutoEllipsis = true };
    private readonly PictureBox thumbnail = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom };
    private readonly Button downloadAll = new SoftButton { Text = "Download All", Symbol = ButtonSymbol.Download, AutoSize = true, Enabled = false };
    private readonly System.Windows.Forms.Timer detectDelay = new System.Windows.Forms.Timer { Interval = 350 };
    private readonly LinkLabel retry = new LinkLabel { Text = "Retry", AutoSize = true, Visible = false };
    private readonly ToolTip details = new ToolTip();
    private System.Threading.CancellationTokenSource detection;
    private readonly Button add = new SoftButton { Text = "Add to Queue", Symbol = ButtonSymbol.Add, AutoSize = true, Enabled = false };
    private readonly CheckBox startup = new CheckBox { Text = "Start with Windows", AutoSize = true };
    private readonly Label status = new Label
    {
        Dock = DockStyle.Fill, AutoEllipsis = true, Height = 36, TextAlign = ContentAlignment.MiddleLeft
    };
    private readonly ListView list = CreateJobList();
    private readonly ListView downloads = CreateJobList(true);
    private readonly Queue<Download> pending = new Queue<Download>();
    private readonly Queue<Download> scheduled = new Queue<Download>();
    private readonly Queue<Download> next = new Queue<Download>();
    private string savedFolder;
    private readonly NotifyIcon tray;
    private readonly Icon appIcon;
    private readonly Icon trayIcon;
    private readonly bool startHidden;
    private bool firstShow = true;
    private bool quitting;

    private Media media;
    private readonly TextBox profile = new TextBox { Dock = DockStyle.Fill, AccessibleName = "Profile URL" };
    private readonly Label scanStatus = new Label { Text = "YouTube · TikTok · Instagram Reels · Facebook Reels", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private readonly LinkLabel scanDetails = new LinkLabel { Text = "Details", AutoSize = true, Anchor = AnchorStyles.Right, Visible = false };
    private string scanError;
    private readonly Label selectionCount = FieldLabel("0 selected");
    private readonly ListView uploads = new ListView
    {
        Dock = DockStyle.Fill, View = View.Details, CheckBoxes = true, FullRowSelect = true,
        BorderStyle = BorderStyle.None, ShowItemToolTips = true, HideSelection = false
    };
    private readonly CheckBox selectUploads = new CheckBox { Text = "Select all", AutoSize = true };
    private readonly List<ListViewItem> allUploads = new List<ListViewItem>();
    private readonly DateTimePicker fromDate = DateFilter("From");
    private readonly DateTimePicker toDate = DateFilter("To");
    private readonly ComboBox dateOrder = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 130, AccessibleName = "Upload order" };
    private readonly Label dateStatus = FieldLabel("");
    private readonly Button stopDates = new Button { Text = "Stop dates", AutoSize = true, Visible = false };
    private System.Threading.CancellationTokenSource dateRequest;
    private readonly Dictionary<string, Tuple<DateTime, string>> knownDates = new Dictionary<string, Tuple<DateTime, string>>();
    private bool hasDuration;
    private const int UploadPageSize = 100;
    private readonly List<ListViewItem> uploadRows = new List<ListViewItem>();
    private readonly HashSet<ListViewItem> checkedUploads = new HashSet<ListViewItem>();
    private readonly Button previousUploads = new Button { Text = "Previous", AutoSize = true };
    private readonly Button nextUploads = new Button { Text = "Next", AutoSize = true };
    private readonly Label uploadPageLabel = new Label { AutoSize = true, Margin = new Padding(8, 6, 8, 0) };
    private int uploadPage;
    private readonly ComboBox uploadFormat = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 168, AccessibleName = "Preferred format" };
    private readonly Button scanUploads = new SoftButton { Text = "Scan uploads", AutoSize = true };
    private readonly Button queueUploads = new SoftButton { Text = "Add to Queue", AutoSize = true, Enabled = false };
    private readonly Button downloadUploads = new SoftButton { Text = "Download Selected", AutoSize = true, Enabled = false };
    private System.Threading.CancellationTokenSource uploadScan;
    private bool updatingUploadChecks;

    public SnatchrWindow(bool startHidden)
    {
        this.startHidden = startHidden;
        Text = "Snatchr";
        appIcon = LoadIcon(new Size(32, 32));
        trayIcon = LoadIcon(SystemInformation.SmallIconSize);
        Icon = appIcon;
        Font = new Font("Segoe UI", 10);
        BackColor = Color.FromArgb(245, 247, 251);
        ForeColor = Color.FromArgb(20, 32, 54);
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = true;
        MinimizeBox = true;
        MinimumSize = new Size(810, 620);
        ClientSize = new Size(960, Math.Min(790, Screen.PrimaryScreen.WorkingArea.Height - 55));
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;

        StyleButton(add, Color.FromArgb(230, 236, 246), ForeColor);
        StyleButton(download, Color.FromArgb(0, 97, 175), Color.White);
        StyleButton(downloadAll, Color.FromArgb(0, 97, 175), Color.White);
        downloadAll.MinimumSize = new Size(0, 36);
        var browse = new SoftButton { Text = "Browse…", AutoSize = true };
        foreach (var action in new[] { startSelected, removeSelected, cancelDownload, openFolder, clearDone, removeHistory })
            StyleButton(action, Color.FromArgb(232, 238, 246), Color.FromArgb(33, 54, 80));
        details.SetToolTip(cancelDownload, "Cancel download");
        details.SetToolTip(openFolder, "Open download folder");
        details.SetToolTip(startSelected, "Download selected");
        details.SetToolTip(removeSelected, "Remove selected (Delete)");
        StyleButton(browse, Color.FromArgb(230, 236, 246), ForeColor);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(22, 4, 22, 14), ColumnCount = 2, RowCount = 5 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        for (int row = 0; row < 5; row++)
            layout.RowStyles.Add(new RowStyle(row == 3 ? SizeType.Percent : SizeType.AutoSize, row == 3 ? 100 : 0));

        Bitmap headerImage;
        using (var stream = typeof(SnatchrWindow).Assembly.GetManifestResourceStream("Snatchr.png"))
        using (var image = Image.FromStream(stream))
            headerImage = new Bitmap(image);
        url.AccessibleName = "Media link";
        url.HandleCreated += delegate { SetCueBanner(url.Handle, 0x1501, new IntPtr(1), "Paste a media link"); };
        AddWide(layout, WrapTextBox(url), 0);
        var preview = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Height = 70, BackColor = Color.White, CellBorderStyle = TableLayoutPanelCellBorderStyle.None,
            Padding = new Padding(9, 5, 9, 5), Margin = new Padding(3, 8, 3, 4), ColumnCount = 3, RowCount = 3
        };
        preview.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 76));
        preview.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        preview.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        preview.RowStyles.Add(new RowStyle(SizeType.Percent, 58));
        preview.RowStyles.Add(new RowStyle(SizeType.Percent, 42));
        preview.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        thumbnail.BackColor = Color.FromArgb(237, 241, 247);
        RoundControl(thumbnail, 6);
        preview.Controls.Add(thumbnail, 0, 0);
        preview.SetRowSpan(thumbnail, 3);
        status.Font = new Font(Font.FontFamily, 10, FontStyle.Bold);
        preview.Controls.Add(status, 1, 0);
        source.ForeColor = Color.FromArgb(73, 88, 108);
        preview.Controls.Add(source, 1, 1);
        preview.Controls.Add(sizeEstimate, 1, 2);
        preview.SetColumnSpan(sizeEstimate, 2);
        retry.Anchor = AnchorStyles.Left;
        preview.Controls.Add(retry, 2, 0);
        var mediaPanel = new TableLayoutPanel { Dock = DockStyle.Fill, Height = 148, ColumnCount = 2, RowCount = 1 };
        mediaPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48));
        mediaPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52));
        mediaPanel.Controls.Add(new RoundedFrame(preview, 11)
        {
            Dock = DockStyle.Fill, Margin = new Padding(0, 6, 8, 3), Padding = new Padding(1)
        }, 0, 0);

        var mediaActions = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        mediaActions.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        mediaActions.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        mediaActions.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        var qualityLabel = FieldLabel("Quality");
        qualityLabel.Margin = new Padding(3, 1, 3, 1);
        mediaActions.Controls.Add(qualityLabel, 0, 0);
        mediaActions.Controls.Add(quality, 0, 1);
        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(3, 0, 3, 3)
        };
        download.MinimumSize = add.MinimumSize = new Size(0, 33);
        actions.Controls.Add(download);
        actions.Controls.Add(add);
        mediaActions.Controls.Add(actions, 0, 2);
        mediaPanel.Controls.Add(mediaActions, 1, 0);
        AddWide(layout, mediaPanel, 1);

        folder.AccessibleName = "Download folder";
        var folderFrame = WrapTextBox(folder);
        folderFrame.Margin = new Padding(3, 5, 3, 3);
        browse.Margin = new Padding(3, 5, 3, 3);
        layout.Controls.Add(folderFrame, 0, 2);
        layout.Controls.Add(browse, 1, 2);

        var lists = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        lists.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        lists.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        lists.RowStyles.Add(new RowStyle(SizeType.Percent, 65));
        lists.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        lists.RowStyles.Add(new RowStyle(SizeType.Percent, 35));
        lists.Controls.Add(CreateListHeader(downloadsHeading, clearDone, removeHistory, cancelDownload, openFolder), 0, 0);
        lists.Controls.Add(WrapList(downloads), 0, 1);
        lists.Controls.Add(CreateListHeader(queueHeading, removeSelected, startSelected), 0, 2);
        lists.Controls.Add(WrapList(list), 0, 3);
        downloads.MultiSelect = false;
        downloads.MouseClick += delegate(object sender, MouseEventArgs e)
        {
            var hit = downloads.HitTest(e.Location);
            if (e.Button == MouseButtons.Left && hit.Item != null && hit.SubItem == hit.Item.SubItems[5])
                InvokeDownloadAction((Download)hit.Item.Tag);
        };
        downloads.KeyDown += delegate(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter && SelectedDownload() != null)
            {
                e.SuppressKeyPress = true;
                InvokeDownloadAction(SelectedDownload());
            }
        };
        clearDone.Click += delegate { ClearCompleted(); };
        removeHistory.Click += delegate
        {
            var job = SelectedDownload();
            if (job != null && !running.Contains(job) && !job.Completed) job.Row.Remove();
            UpdateJobs();
        };
        AddWide(layout, lists, 3);
        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, Height = 47, BackColor = Color.FromArgb(235, 241, 248), ColumnCount = 2 };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        startup.Anchor = AnchorStyles.Left;
        downloadAll.Anchor = AnchorStyles.Right;
        footer.Controls.Add(startup, 0, 0);
        footer.Controls.Add(downloadAll, 1, 0);
        RoundControl(footer, 9);
        AddWide(layout, footer, 4);
        var uploadView = CreateUploadView();
        var navigation = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 46, Padding = new Padding(22, 5, 0, 0) };
        var singleMode = new SoftButton { Text = "Single Link", AutoSize = true };
        var uploadMode = new SoftButton { Text = "Browse Uploads", AutoSize = true };
        var settings = new SoftButton { Text = "Settings", AutoSize = true };
        StyleButton(settings, Color.White, ForeColor);
        settings.Click += delegate { ShowSessionSettings(); };
        navigation.Controls.Add(new PictureBox
        {
            Image = headerImage, Size = new Size(34, 34), SizeMode = PictureBoxSizeMode.Zoom,
            Margin = new Padding(0, 0, 12, 0), AccessibleName = "Snatchr"
        });
        navigation.Controls.AddRange(new Control[] { singleMode, uploadMode, settings });
        Action<Control, Button> showView = (view, selected) =>
        {
            layout.Visible = view == layout;
            uploadView.Visible = view == uploadView;
            foreach (var button in new[] { singleMode, uploadMode })
                StyleButton(button, button == selected ? Color.FromArgb(0, 97, 175) : Color.White,
                    button == selected ? Color.White : ForeColor);
        };
        singleMode.Click += delegate { showView(layout, singleMode); };
        uploadMode.Click += delegate { showView(uploadView, uploadMode); };
        Controls.Add(layout);
        Controls.Add(uploadView);
        Controls.Add(navigation);
        showView(layout, singleMode);

        var menu = new ContextMenuStrip();
        menu.Items.Add("Open Snatchr", null, delegate { OpenWindow(); });
        menu.Items.Add("Settings", null, delegate { OpenWindow(); ShowSessionSettings(); });
        menu.Items.Add("Exit", null, delegate { ExitApp(); });
        tray = new NotifyIcon { Icon = trayIcon, Text = "Snatchr", ContextMenuStrip = menu, Visible = true };
        tray.MouseClick += delegate(object sender, MouseEventArgs e) { if (e.Button == MouseButtons.Left) OpenWindow(); };

        savedFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        var saved = File.Exists(Settings) ? File.ReadAllLines(Settings) : new string[0];
        startup.Checked = saved.Length < 1 || saved[0] == "true";
        if (saved.Length >= 2 && !String.IsNullOrWhiteSpace(saved[1])) savedFolder = saved[1];
        int savedLimit;
        if (saved.Length > 2 && int.TryParse(saved[2], out savedLimit) && savedLimit >= 5 && savedLimit <= 10)
            maxDownloads = savedLimit;
        UpdateJobs();
        folder.Text = savedFolder;
        startup.CheckedChanged += delegate { SaveSettings(); RegisterStartup(); };
        if (!startHidden) RegisterStartup();
        SetStatus("Paste a link to show its available formats.", false);
        url.TextChanged += delegate { HandleLinkChange(); };
        detectDelay.Tick += async delegate
        {
            detectDelay.Stop();
            await InspectAsync();
        };
        retry.LinkClicked += async delegate { await InspectAsync(); };
        add.Click += delegate { Submit(false); };
        download.Click += delegate { Submit(true); };
        downloadAll.Click += delegate { DownloadAll(); };
        list.SelectedIndexChanged += delegate { UpdateQueueActions(); };
        downloads.SelectedIndexChanged += delegate { UpdateDownloadActions(); };
        cancelDownload.Click += delegate { CancelSelectedDownload(); };
        openFolder.Click += delegate { OpenSelectedFolder(); };
        startSelected.Click += delegate { ApplySelection(true); };
        removeSelected.Click += delegate { ApplySelection(false); };
        list.KeyDown += delegate(object sender, KeyEventArgs e)
        {
            if (e.KeyCode != Keys.Delete || list.SelectedItems.Count == 0) return;
            e.SuppressKeyPress = true;
            ApplySelection(false);
        };
        browse.Click += delegate
        {
            try
            {
                string selected = FolderPicker.Select(Handle, Directory.Exists(folder.Text.Trim()) ? folder.Text.Trim() : savedFolder);
                if (selected != null) SaveSelectedFolder(selected);
            }
            catch (Exception e) { status.Text = "Could not open the folder picker. " + e.Message; }
        };
        folder.TextChanged += delegate { saveFolderDelay.Stop(); saveFolderDelay.Start(); };
        saveFolderDelay.Tick += delegate
        {
            saveFolderDelay.Stop();
            if (Directory.Exists(folder.Text.Trim())) CommitFolder();
        };
        folder.Leave += delegate { CommitFolder(); };
        FormClosing += delegate(object sender, FormClosingEventArgs e)
        {
            if (e.CloseReason != CloseReason.UserClosing || quitting) return;
            e.Cancel = true;
            CommitFolder();
            Hide();
        };
        FormClosed += delegate
        {
            saveFolderDelay.Dispose();
            if (dateRequest != null) dateRequest.Cancel();
            detectDelay.Dispose();
            if (detection != null) detection.Cancel();
            ReplaceThumbnail(null);
            details.Dispose();
            tray.Dispose();
            headerImage.Dispose();
            trayIcon.Dispose();
            appIcon.Dispose();
            menu.Dispose();
        };
    }

    protected override void SetVisibleCore(bool value)
    {
        if (firstShow && value)
        {
            firstShow = false;
            if (startHidden)
            {
                if (!IsHandleCreated) CreateHandle();
                value = false;
            }
        }
        base.SetVisibleCore(value);
    }

    private static Label FieldLabel(string text)
    {
        return new Label { Text = text, AutoSize = true, Margin = new Padding(3, 9, 3, 3) };
    }

    private static Icon LoadIcon(Size size)
    {
        using (var stream = typeof(SnatchrWindow).Assembly.GetManifestResourceStream("Snatchr.ico"))
        using (var icon = new Icon(stream, size))
            return (Icon)icon.Clone();
    }

    private static Control WrapTextBox(TextBox textBox)
    {
        textBox.BorderStyle = BorderStyle.None;
        textBox.Dock = DockStyle.Top;
        return new RoundedFrame(textBox, 8)
        {
            Dock = DockStyle.Fill, Height = 34, Padding = new Padding(10, 7, 10, 5)
        };
    }

    private static GraphicsPath RoundedPath(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        float diameter = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static void RoundControl(Control control, int radius)
    {
        Action apply = delegate
        {
            if (control.Width < 2 || control.Height < 2) return;
            using (var shape = RoundedPath(control.ClientRectangle, radius))
            {
                var previous = control.Region;
                control.Region = new Region(shape);
                if (previous != null) previous.Dispose();
            }
        };
        control.SizeChanged += delegate { apply(); };
        apply();
    }

    private sealed class RoundedFrame : Panel
    {
        private readonly int radius;
        public RoundedFrame(Control content, int radius)
        {
            this.radius = radius;
            DoubleBuffered = true;
            BackColor = Color.White;
            Controls.Add(content);
            RoundControl(this, radius);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (Width < 2 || Height < 2) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var edge = RoundedPath(new RectangleF(.5f, .5f, Width - 1, Height - 1), radius))
            using (var border = new Pen(Color.FromArgb(210, 221, 235)))
                e.Graphics.DrawPath(border, edge);
        }
    }

    private enum ButtonSymbol { None, Download, Add, Remove, Stop, Folder }

    private sealed class SoftButton : Button
    {
        public ButtonSymbol Symbol { get; set; }
        public Color HoverInk { get; set; }
        private bool hovered;

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            hovered = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hovered = false;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var bounds = ClientRectangle;
            if (bounds.Width < 2 || bounds.Height < 2) return;
            e.Graphics.Clear(Parent == null ? SystemColors.Control : Parent.BackColor);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var background = Enabled ? (hovered ? ControlPaint.Dark(BackColor, 0.07f) : BackColor) : Color.FromArgb(221, 229, 241);
            using (var shape = RoundedPath(new RectangleF(0, 0, bounds.Width - 1, bounds.Height - 1), 8))
            using (var fill = new SolidBrush(background))
                e.Graphics.FillPath(fill, shape);

            var foreground = ForeColor;
            if (!Enabled) foreground = Color.FromArgb(84, 102, 125);
            else if (hovered && !HoverInk.IsEmpty) foreground = HoverInk;
            var textBounds = bounds;
            if (Symbol != ButtonSymbol.None)
            {
                int x = Text.Length == 0 ? bounds.Width / 2 : 15;
                DrawSymbol(e.Graphics, foreground, x, bounds.Height / 2);
                if (Text.Length != 0) { textBounds.X += 20; textBounds.Width -= 20; }
            }
            TextRenderer.DrawText(e.Graphics, Text, Font, textBounds, foreground,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                (ShowKeyboardCues ? TextFormatFlags.Default : TextFormatFlags.HidePrefix));
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(bounds, -5, -5));
        }
        private void DrawSymbol(Graphics graphics, Color color, int x, int y)
        {
            using (var pen = new Pen(color, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                switch (Symbol)
                {
                    case ButtonSymbol.Download:
                        graphics.DrawLine(pen, x, y - 6, x, y + 3);
                        graphics.DrawLines(pen, new[] { new Point(x - 4, y - 1), new Point(x, y + 3), new Point(x + 4, y - 1) });
                        graphics.DrawLine(pen, x - 5, y + 6, x + 5, y + 6);
                        break;
                    case ButtonSymbol.Add:
                        graphics.DrawLine(pen, x - 5, y, x + 5, y);
                        graphics.DrawLine(pen, x, y - 5, x, y + 5);
                        break;
                    case ButtonSymbol.Remove:
                        graphics.DrawLine(pen, x - 6, y - 4, x + 6, y - 4);
                        graphics.DrawLines(pen, new[] { new Point(x - 2, y - 4), new Point(x - 2, y - 6), new Point(x + 2, y - 6), new Point(x + 2, y - 4) });
                        graphics.DrawLines(pen, new[] { new Point(x - 5, y - 2), new Point(x - 4, y + 6), new Point(x + 4, y + 6), new Point(x + 5, y - 2) });
                        graphics.DrawLine(pen, x - 1, y - 1, x - 1, y + 3);
                        graphics.DrawLine(pen, x + 1, y - 1, x + 1, y + 3);
                        break;
                    case ButtonSymbol.Stop:
                        using (var shape = RoundedPath(new RectangleF(x - 5.5f, y - 5.5f, 11, 11), 2))
                            graphics.DrawPath(pen, shape);
                        break;
                    case ButtonSymbol.Folder:
                        graphics.DrawPolygon(pen, new[]
                        {
                            new Point(x - 7, y + 5), new Point(x - 7, y - 5), new Point(x - 2, y - 5),
                            new Point(x, y - 3), new Point(x + 7, y - 3), new Point(x + 7, y + 5)
                        });
                        graphics.DrawLine(pen, x - 7, y, x + 7, y);
                        break;
                }
            }
        }
    }

    private static void StyleButton(Button button, Color background, Color foreground)
    {
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 0;
        button.BackColor = background;
        button.ForeColor = foreground;
        var soft = button as SoftButton;
        int left = soft != null && soft.Symbol != ButtonSymbol.None && button.Text.Length > 0 ? 29 : 9;
        button.Padding = new Padding(left, 1, 9, 1);
        RoundControl(button, 8);
    }

    private void SetStatus(string message, bool showRetry)
    {
        status.Text = message;
        retry.Visible = showRetry;
        details.SetToolTip(status, message);
    }

    private static bool TryReadLink(string text, out Uri link)
    {
        return Uri.TryCreate(text.Trim(), UriKind.Absolute, out link)
            && (link.Scheme == "http" || link.Scheme == "https")
            && !String.IsNullOrEmpty(link.Host);
    }

    private void HandleLinkChange()
    {
        detectDelay.Stop();
        if (detection != null)
        {
            var previous = detection;
            detection = null;
            previous.Cancel();
        }
        media = null;
        source.Text = "";
        sizeEstimate.Text = "";
        ReplaceThumbnail(null);
        selectedChoice = null;
        while (quality.Controls.Count > 0) quality.Controls[0].Dispose();
        quality.AutoScrollPosition = Point.Empty;
        add.Enabled = download.Enabled = false;

        Uri link;
        if (TryReadLink(url.Text, out link))
        {
            SetStatus("Detecting formats…", false);
            detectDelay.Start();
        }
        else
            SetStatus(String.IsNullOrWhiteSpace(url.Text) ? "Paste a link to show its available formats." : "Enter a complete HTTP or HTTPS link.", false);
    }

    private sealed class QualityButton : RadioButton
    {
        private bool hovered;

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            hovered = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hovered = false;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width < 2 || Height < 2) return;
            e.Graphics.Clear(Parent.BackColor);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

            var selectedBlue = Color.FromArgb(0, 97, 175);
            var fillColor = Checked ? selectedBlue
                : hovered ? Color.FromArgb(218, 230, 247) : Color.FromArgb(234, 240, 249);
            var edgeColor = Checked ? selectedBlue : Color.FromArgb(190, 204, 224);
            using (var shape = RoundedPath(new RectangleF(.5f, .5f, Width - 1, Height - 1), 8))
            using (var fill = new SolidBrush(fillColor))
            using (var edge = new Pen(edgeColor))
            {
                e.Graphics.FillPath(fill, shape);
                e.Graphics.DrawPath(edge, shape);
            }

            var textColor = Checked ? Color.White : ForeColor;
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, textColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -5, -5), textColor, fillColor);
        }
    }

    private void AddQualityButton(Choice choice)
    {
        var button = new QualityButton
        {
            Appearance = Appearance.Button, AutoSize = true, MinimumSize = new Size(54, 33),
            Text = choice.ButtonLabel, AccessibleName = choice.ToString(),
            TextAlign = ContentAlignment.MiddleCenter, FlatStyle = FlatStyle.Flat,
            Padding = new Padding(5, 0, 5, 0), Margin = new Padding(0, 3, 5, 0)
        };
        button.CheckedChanged += delegate
        {
            button.Invalidate();
            if (button.Checked)
            {
                selectedChoice = choice;
                sizeEstimate.Text = FormatEstimate(choice.EstimatedBytes);
            }
        };
        quality.Controls.Add(button);
    }

    private static void AddWide(TableLayoutPanel layout, Control control, int row)
    {
        layout.Controls.Add(control, 0, row);
        layout.SetColumnSpan(control, 2);
    }

    private void OpenWindow()
    {
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    private void ExitApp()
    {
        if (running.Count > 0)
        {
            OpenWindow();
            status.Text = "Wait for the queue to finish before exiting.";
            return;
        }
        CommitFolder();
        if (uploadScan != null) uploadScan.Cancel();
        quitting = true;
        Close();
    }

    protected override bool ProcessDialogKey(Keys keyData)
    {
        if (keyData != Keys.Enter || !folder.Focused) return base.ProcessDialogKey(keyData);
        CommitFolder(true);
        return true;
    }

    private void SaveSelectedFolder(string selected)
    {
        folder.Text = selected;
        CommitFolder(true);
    }

    private static string DownloadFolderPath(string text)
    {
        string value = Environment.ExpandEnvironmentVariables(text.Trim().Trim('"'));
        if (!Regex.IsMatch(value, @"^(?:[A-Za-z]:[\\/]|[\\/]{2}[^\\/]+[\\/][^\\/]+)"))
            throw new ArgumentException("Enter a full download folder path.");
        string path = Path.GetFullPath(value);
        string root = Path.GetPathRoot(path);
        return path.Length > root.Length ? path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : path;
    }

    private void CommitFolder(bool confirm = false)
    {
        saveFolderDelay.Stop();
        try
        {
            string path = DownloadFolderPath(folder.Text);
            if (path != savedFolder || confirm)
            {
                string previous = savedFolder;
                savedFolder = path;
                if (!SaveSettings()) { savedFolder = previous; return; }
            }
            if (confirm)
            {
                folder.Text = path;
                saveFolderDelay.Stop();
                status.Text = "Download folder saved.";
            }
        }
        catch (Exception e) { if (confirm) status.Text = e.Message; }
    }

    private bool SaveSettings()
    {
        try
        {
            File.WriteAllLines(Settings, new[] { startup.Checked ? "true" : "false", savedFolder, maxDownloads.ToString(CultureInfo.InvariantCulture) });
            return true;
        }
        catch (Exception e) { status.Text = "Could not save settings. " + e.Message; return false; }
    }

    private void RegisterStartup()
    {
        try
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                var command = Quote(Application.ExecutablePath) + " --tray";
                if (startup.Checked) key.SetValue("Snatchr", command);
                else key.DeleteValue("Snatchr", false);
            }
        }
        catch (Exception e) { status.Text = "Could not update Windows startup. " + e.Message; }
    }

    private async Task InspectAsync()
    {
        Uri link;
        if (detection != null || !TryReadLink(url.Text, out link)) return;

        var request = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(30));
        detection = request;
        SetStatus("Detecting formats on " + link.Host + "…", false);
        try
        {
            var result = await RunAsync(new[] { "--socket-timeout", "8", "--retries", "0",
                "--extractor-retries", "0", "--flat-playlist", "--dump-single-json", "--", link.AbsoluteUri }, null, request.Token);
            if (detection != request || IsDisposed) return;
            var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var item = serializer.Deserialize<Dictionary<string, object>>(result);
            if (item.ContainsKey("entries")) throw new InvalidOperationException("Paste a link to an individual video or audio item.");
            media = new Media { Link = link.AbsoluteUri, Title = Read(item, "title") };
            if (String.IsNullOrEmpty(media.Title)) media.Title = link.Host;
            object formatList;
            var entries = item.TryGetValue("formats", out formatList) ? formatList as System.Collections.IEnumerable : null;
            var formats = (entries ?? new[] { item }).OfType<Dictionary<string, object>>()
                .Where(format => Read(format, "has_drm") != "True").ToArray();
            var sizes = new SortedSet<int>(formats.Select(Resolution).Where(size => size > 0));
            double duration = PositiveNumber(item, "duration");
            foreach (int size in sizes.Where(n => n >= 720))
                AddQualityButton(new Choice(size, size + "p", "MP4 · " + size + "p", EstimateVideo(formats, size, duration)));
            if (quality.Controls.Count == 0 && sizes.Count != 0)
            {
                string fallback = sizes.Max + "p (best available)";
                AddQualityButton(new Choice(sizes.Max, fallback, "MP4 · " + fallback, EstimateVideo(formats, sizes.Max, duration)));
            }
            if (formats.Any(format => Read(format, "acodec") != "none"))
                AddQualityButton(new Choice(0, "Audio (MP3)", "Audio · MP3", duration * 245000 / 8));
            if (quality.Controls.Count == 0) throw new InvalidOperationException("No video resolution or audio format was reported for this link.");
            ((RadioButton)quality.Controls[0]).Checked = true;
            add.Enabled = download.Enabled = true;
            SetStatus(media.Title, false);
            source.Text = PreviewDetails(item, link.Host);
            LoadThumbnail(Read(item, "thumbnail"), media);
        }
        catch (OperationCanceledException)
        {
            if (detection == request && !IsDisposed)
                SetStatus("Format detection timed out after 30 seconds. Retry or try another link.", true);
        }
        catch (Exception e)
        {
            if (detection == request && !IsDisposed) SetStatus(e.Message, true);
        }
        finally
        {
            if (detection == request) detection = null;
            request.Dispose();
        }
    }

    private static int Resolution(Dictionary<string, object> format)
    {
        int width, height;
        if (Read(format, "vcodec") == "none" || !Int32.TryParse(Read(format, "height"), out height) || height <= 0)
            return 0;
        return Int32.TryParse(Read(format, "width"), out width) && width > 0 ? Math.Min(width, height) : height;
    }

    private static double PositiveNumber(Dictionary<string, object> item, string key)
    {
        double value;
        return Double.TryParse(Read(item, key), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && value > 0 && !Double.IsInfinity(value) ? value : 0;
    }

    private static double StreamBytes(Dictionary<string, object> format, double duration)
    {
        double bytes = PositiveNumber(format, "filesize");
        if (bytes > 0) return bytes;
        bytes = PositiveNumber(format, "filesize_approx");
        if (bytes > 0) return bytes;
        double kbps = PositiveNumber(format, "tbr");
        if (kbps <= 0 && Read(format, "vcodec") == "none") kbps = PositiveNumber(format, "abr");
        if (kbps <= 0 && Read(format, "acodec") == "none") kbps = PositiveNumber(format, "vbr");
        return kbps * duration * 125;
    }

    private static double EstimateVideo(Dictionary<string, object>[] formats, int resolution, double duration)
    {
        var matching = formats.Where(format => Resolution(format) == resolution).Reverse().ToArray();
        var separateAudio = formats.Reverse().Where(format =>
            Read(format, "vcodec") == "none" && Read(format, "acodec") != "none")
            .OrderByDescending(format => IsAac(Read(format, "acodec"))).FirstOrDefault();
        var separateVideo = matching.Where(format => Read(format, "acodec") == "none")
            .OrderByDescending(format => PositiveNumber(format, "height") == resolution)
            .ThenByDescending(format => Read(format, "vcodec").StartsWith("avc", StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault();
        if (separateAudio != null && separateVideo != null)
        {
            double videoBytes = StreamBytes(separateVideo, duration);
            double audioBytes = StreamBytes(separateAudio, duration);
            return videoBytes > 0 && audioBytes > 0 ? videoBytes + audioBytes : 0;
        }

        var combined = matching.Where(format => Read(format, "acodec") != "none")
            .OrderByDescending(format => PositiveNumber(format, "height") == resolution)
            .ThenByDescending(format => Read(format, "vcodec").StartsWith("avc", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(format => IsAac(Read(format, "acodec"))).FirstOrDefault();
        return combined != null ? StreamBytes(combined, duration) : separateVideo == null ? 0 : StreamBytes(separateVideo, duration);
    }

    private static bool IsAac(string codec)
    {
        return codec.StartsWith("mp4a", StringComparison.OrdinalIgnoreCase)
            || codec.StartsWith("aac", StringComparison.OrdinalIgnoreCase);
    }

    private static string FormatEstimate(double bytes)
    {
        if (bytes <= 0 || Double.IsInfinity(bytes)) return "Size unavailable";
        if (bytes < 100000) return "< 0.1 MB";
        return "About " + (bytes / 1000000).ToString(bytes >= 10000000 ? "N0" : "0.#", CultureInfo.CurrentCulture) + " MB";
    }

    private static string PreviewDetails(Dictionary<string, object> item, string host)
    {
        string site = Read(item, "extractor_key");
        if (String.IsNullOrEmpty(site) || site == "Generic") site = host;
        else if (site == "Youtube") site = "YouTube";
        double seconds;
        if (!Double.TryParse(Read(item, "duration"), NumberStyles.Float, CultureInfo.InvariantCulture, out seconds)
            || seconds <= 0 || seconds > Int32.MaxValue) return site;
        var duration = TimeSpan.FromSeconds(Math.Floor(seconds));
        return site + " · " + duration.ToString(duration.TotalHours < 1 ? @"m\:ss" : @"h\:mm\:ss");
    }

    private async void LoadThumbnail(string address, Media expected)
    {
        Uri imageUri;
        if (!TryReadLink(address, out imageUri)) return;
        try
        {
            using (var client = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 4 * 1024 * 1024 })
            {
                var bytes = await client.GetByteArrayAsync(imageUri);
                if (IsDisposed || media != expected) return;
                using (var input = new MemoryStream(bytes))
                using (var image = Image.FromStream(input))
                    ReplaceThumbnail(new Bitmap(image));
            }
        }
        catch (System.Net.Http.HttpRequestException) { }
        catch (OperationCanceledException) { }
        catch (ArgumentException) { }
    }

    private void ReplaceThumbnail(Image image)
    {
        var previous = thumbnail.Image;
        thumbnail.Image = image;
        if (previous != null) previous.Dispose();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr SetCueBanner(IntPtr handle, int message, IntPtr options, string text);

    private static TableLayoutPanel CreateListHeader(Label heading, params Button[] buttons)
    {
        var header = new TableLayoutPanel { Dock = DockStyle.Fill, Height = 39, ColumnCount = 2, RowCount = 1 };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        heading.Anchor = AnchorStyles.Left;
        heading.Margin = Padding.Empty;
        header.Controls.Add(heading, 0, 0);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, FlowDirection = FlowDirection.RightToLeft };
        actions.Controls.AddRange(buttons);
        header.Controls.Add(actions, 1, 0);
        return header;
    }

    private static ListView CreateJobList(bool history = false)
    {
        var view = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false,
            ShowItemToolTips = true, BorderStyle = BorderStyle.None
        };
        view.Columns.Add("Title", 162);
        view.Columns.Add("Format", 89);
        view.Columns.Add("Status", 83);
        if (history)
        {
            view.Columns[2].Text = "Progress";
            view.Columns.Add("Speed");
            view.Columns.Add("Remaining");
            view.Columns.Add("Action");
            view.OwnerDraw = true;
            view.DrawColumnHeader += (sender, e) => e.DrawDefault = true;
            view.DrawSubItem += delegate(object sender, DrawListViewSubItemEventArgs e)
            {
                double percent;
                if (e.ColumnIndex != 2 || !Double.TryParse(e.SubItem.Text.TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out percent)
                    || !e.SubItem.Text.EndsWith("%"))
                {
                    e.DrawDefault = true;
                    return;
                }
                e.DrawBackground();
                var bar = Rectangle.Inflate(e.Bounds, -5, -3);
                bar.Width = (int)(bar.Width * Math.Min(100, Math.Max(0, percent)) / 100);
                if (bar.Width > 0) e.Graphics.FillRectangle(Brushes.LightSkyBlue, bar);
                TextRenderer.DrawText(e.Graphics, e.SubItem.Text, view.Font, e.Bounds, Color.MidnightBlue,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            };
        }
        view.Resize += delegate
        {
            int width = view.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 4;
            if (width < 300) return;
            int[] shares = history ? new[] { 30, 15, 16, 15, 13, 11 } : new[] { 55, 25, 20 };
            for (int i = 0; i < shares.Length; i++) view.Columns[i].Width = width * shares[i] / 100;
        };
        return view;
    }

    private static Control WrapList(ListView view)
    {
        return new RoundedFrame(view, 10) { Dock = DockStyle.Fill, Padding = new Padding(2, 4, 2, 4) };
    }

    private void UpdateJobs()
    {
        queueHeading.Text = "Queue (" + list.Items.Count + ")";
        UpdateHeading();
        UpdateDownloadActions();
        downloadAll.Enabled = pending.Count > 0;
        UpdateQueueActions();
    }

    private void UpdateQueueActions()
    {
        startSelected.Visible = removeSelected.Visible = list.SelectedItems.Count > 0;
    }

    private Download SelectedDownload()
    {
        return downloads.SelectedItems.Count == 1 ? downloads.SelectedItems[0].Tag as Download : null;
    }

    private void UpdateHeading()
    {
        downloadsHeading.Text = "Downloads  ·  " + running.Count + " of " + maxDownloads + " active  ·  "
            + (running.Sum(j => j.Speed) / 1048576).ToString("0.0") + " MiB/s";
    }

    private void ClearCompleted()
    {
        downloads.BeginUpdate();
        try
        {
            foreach (var row in downloads.Items.Cast<ListViewItem>().Where(r => ((Download)r.Tag).Completed).ToArray())
                row.Remove();
        }
        finally { downloads.EndUpdate(); }
        clearDone.Enabled = false;
        UpdateJobs();
    }

    private void UpdateDownloadActions()
    {
        var job = SelectedDownload();
        cancelDownload.Visible = job != null && running.Contains(job);
        cancelDownload.Enabled = job != null && job.Cancel != null && !job.Cancel.IsCancellationRequested;
        openFolder.Visible = job != null && job.Completed;
        removeHistory.Visible = job != null && !running.Contains(job) && !job.Completed;
    }

    private void InvokeDownloadAction(Download job)
    {
        if (job.Completed) OpenSelectedFolder();
        else if (running.Contains(job)) CancelSelectedDownload();
        else
        {
            job.Row.Remove();
            job.Row.SubItems[2].Text = "Up next";
            job.Row.ToolTipText = job.Media.Title;
            job.Row.SubItems[5].Text = "";
            list.Items.Add(job.Row);
            next.Enqueue(job);
            StartAvailable();
        }
    }

    private void CancelSelectedDownload()
    {
        var job = SelectedDownload();
        if (job == null || job.Cancel == null || job.Cancel.IsCancellationRequested) return;
        job.Row.SubItems[2].Text = "Canceling…";
        job.Cancel.Cancel();
        UpdateDownloadActions();
    }

    private void OpenSelectedFolder()
    {
        var job = SelectedDownload();
        if (job == null || !job.Completed) return;
        try
        {
            if (!Directory.Exists(job.Folder)) throw new DirectoryNotFoundException("The saved download folder no longer exists.");
            using (Process.Start(new ProcessStartInfo(job.Folder) { UseShellExecute = true })) { }
        }
        catch (Exception e) { SetStatus(e.Message, false); }
    }

    private void ApplySelection(bool start)
    {
        var jobs = list.SelectedItems.Cast<ListViewItem>().Select(row => (Download)row.Tag).ToArray();
        if (jobs.Length == 0) return;
        var selected = new HashSet<Download>(jobs);
        RemoveJobs(pending, selected);
        RemoveJobs(scheduled, selected);
        RemoveJobs(next, selected);
        foreach (var job in jobs)
        {
            if (start)
            {
                job.Row.SubItems[2].Text = "Up next";
                next.Enqueue(job);
            }
            else job.Row.Remove();
        }
        UpdateJobs();
        list.Focus();
        if (start) StartAvailable();
    }

    private static void RemoveJobs(Queue<Download> queue, HashSet<Download> selected)
    {
        int count = queue.Count;
        for (int i = 0; i < count; i++)
        {
            var job = queue.Dequeue();
            if (!selected.Contains(job)) queue.Enqueue(job);
        }
    }

    private Control CreateUploadView()
    {
        var view = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(22, 6, 22, 14), ColumnCount = 1, RowCount = 6 };
        view.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        view.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        view.RowStyles.Add(new RowStyle(SizeType.Absolute, 33));
        view.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        view.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        view.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        view.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
        var search = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        search.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        search.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        search.Controls.Add(WrapTextBox(profile), 0, 0);
        search.Controls.Add(scanUploads, 1, 0);
        profile.HandleCreated += delegate { SetCueBanner(profile.Handle, 0x1501, new IntPtr(1), "Paste a profile or channel link"); };
        scanUploads.Anchor = AnchorStyles.Left;
        scanStatus.AutoEllipsis = true;
        var scanSummary = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        scanSummary.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        scanSummary.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        scanSummary.Controls.Add(scanStatus, 0, 0);
        scanSummary.Controls.Add(scanDetails, 1, 0);
        scanDetails.LinkClicked += delegate
        {
            if (!String.IsNullOrEmpty(scanError))
                MessageBox.Show(this, scanError, "Scan details", MessageBoxButtons.OK, MessageBoxIcon.Information);
        };
        view.Controls.Add(search, 0, 0);
        view.Controls.Add(scanSummary, 0, 1);
        var paging = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        paging.Controls.AddRange(new Control[] { selectUploads, previousUploads, uploadPageLabel, nextUploads });
        selectUploads.Margin = new Padding(3, 5, 12, 0);
        var filters = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        dateOrder.Items.AddRange(new object[] { "Newest first", "Oldest first", "Scan order" });
        dateOrder.SelectedIndex = 0;
        var reset = new Button { Text = "Reset dates", AutoSize = true };
        filters.Controls.AddRange(new Control[] { FieldLabel("From"), fromDate, FieldLabel("To"), toDate, dateOrder, reset });
        paging.Controls.AddRange(new Control[] { dateStatus, stopDates });
        view.Controls.Add(filters, 0, 2);
        view.Controls.Add(paging, 0, 3);
        fromDate.ValueChanged += delegate { FilterUploads(true); };
        toDate.ValueChanged += delegate { FilterUploads(true); };
        dateOrder.SelectedIndexChanged += delegate { FilterUploads(true); };
        reset.Click += delegate { fromDate.Checked = toDate.Checked = false; FilterUploads(true); };
        stopDates.Click += delegate { stopDates.Visible = false; if (dateRequest != null) dateRequest.Cancel(); };
        selectUploads.Enabled = false;
        uploads.Columns.Add("Title", 375);
        uploads.Columns.Add("Type", 100);
        uploads.Columns.Add("Duration", 0);
        uploads.Columns.Add("Uploaded", 145);
        uploads.Resize += delegate { FitUploadColumns(); };
        view.Controls.Add(WrapList(uploads), 0, 4);

        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, BackColor = Color.FromArgb(235, 241, 248) };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int index = 0; index < 3; index++) footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        selectionCount.Anchor = AnchorStyles.Left;
        uploadFormat.Anchor = AnchorStyles.Left;
        uploadFormat.Items.AddRange(new object[] { "MP4 · Best available", "MP4 · 1080p preferred", "MP4 · 720p preferred", "Audio · MP3" });
        uploadFormat.SelectedIndex = 0;
        footer.Controls.Add(selectionCount, 0, 0);
        footer.Controls.Add(uploadFormat, 1, 0);
        footer.Controls.Add(queueUploads, 2, 0);
        footer.Controls.Add(downloadUploads, 3, 0);
        foreach (var button in new[] { scanUploads, queueUploads, downloadUploads })
        {
            button.Anchor = AnchorStyles.Left;
            button.MinimumSize = new Size(0, 34);
            StyleButton(button, button == queueUploads ? Color.White : Color.FromArgb(0, 97, 175),
                button == queueUploads ? ForeColor : Color.White);
        }
        view.Controls.Add(footer, 0, 5);

        scanUploads.Click += async delegate { await ScanUploadsAsync(); };
        profile.KeyDown += async delegate(object sender, KeyEventArgs e)
        {
            if (e.KeyCode != Keys.Enter || uploadScan != null) return;
            e.SuppressKeyPress = true;
            await ScanUploadsAsync();
        };
        selectUploads.Click += delegate
        {
            if (checkedUploads.Count < uploadRows.Count) checkedUploads.UnionWith(uploadRows);
            else checkedUploads.Clear();
            SetVisibleUploadChecks();
            UpdateUploadSelection();
        };
        previousUploads.Click += delegate { uploadPage--; ShowUploadPage(); };
        nextUploads.Click += delegate { uploadPage++; ShowUploadPage(); };
        uploads.ItemChecked += delegate(object sender, ItemCheckedEventArgs e)
        {
            if (updatingUploadChecks) return;
            if (e.Item.Checked) checkedUploads.Add(e.Item);
            else checkedUploads.Remove(e.Item);
            UpdateUploadSelection();
        };
        queueUploads.Click += delegate { SubmitUploads(false); };
        downloadUploads.Click += delegate { SubmitUploads(true); };
        UpdateUploadSelection();
        return view;
    }

    private void SetVisibleUploadChecks()
    {
        updatingUploadChecks = true;
        try { foreach (ListViewItem row in uploads.Items) row.Checked = checkedUploads.Contains(row); }
        finally { updatingUploadChecks = false; }
    }

    private void ShowUploadPage(bool preserveScroll = false)
    {
        updatingUploadChecks = true;
        int top = preserveScroll && uploads.TopItem != null ? uploads.TopItem.Index : 0;
        uploads.BeginUpdate();
        try
        {
            uploads.Items.Clear();
            var rows = uploadRows.Skip(uploadPage * UploadPageSize).Take(UploadPageSize).ToArray();
            foreach (var row in rows) row.Checked = checkedUploads.Contains(row);
            if (rows.Length > 0) uploads.Items.AddRange(rows);
        }
        finally { uploads.EndUpdate(); updatingUploadChecks = false; }
        if (top > 0 && top < uploads.Items.Count) uploads.TopItem = uploads.Items[top];
        UpdateUploadSelection();
    }

    private void UpdateUploadSelection()
    {
        int count = checkedUploads.Count;
        int total = uploadRows.Count;
        int pages = (total + UploadPageSize - 1) / UploadPageSize;
        selectUploads.Enabled = total > 0;
        selectUploads.CheckState = count == 0 ? CheckState.Unchecked
            : count == total ? CheckState.Checked : CheckState.Indeterminate;
        previousUploads.Enabled = uploadPage > 0;
        nextUploads.Enabled = uploadPage + 1 < pages;
        uploadPageLabel.Text = pages == 0 ? "" : "Page " + (uploadPage + 1) + " of " + pages;
        selectionCount.Text = count.ToString("N0") + " selected";
        queueUploads.Enabled = downloadUploads.Enabled = count > 0 && !finalizingReelTitles;
    }

    private static bool IsSite(Uri url, string domain)
    {
        return url.Host.Equals(domain, StringComparison.OrdinalIgnoreCase)
            || url.Host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);
    }

    private static Uri ReadProfile(string text, out string site)
    {
        site = "";
        Uri url;
        if (!TryReadLink(text, out url)) return null;
        string path = url.AbsolutePath.Trim('/');
        string normalized;
        if (IsSite(url, "youtube.com") && Regex.IsMatch(path, @"^(?:@[^/]+|(?:channel|user|c)/[^/]+)(?:/(?:videos|shorts|streams|featured))?$", RegexOptions.IgnoreCase))
        {
            site = "YouTube";
            normalized = "https://www.youtube.com/" + Regex.Replace(path, @"/(?:videos|shorts|streams|featured)$", "", RegexOptions.IgnoreCase);
        }
        else if (IsSite(url, "tiktok.com") && Regex.IsMatch(path, @"^@[A-Za-z0-9._]+$"))
        {
            site = "TikTok";
            normalized = "https://www.tiktok.com/" + path;
        }
        else if (IsSite(url, "instagram.com") && Regex.IsMatch(path, @"^[A-Za-z0-9._]+(?:/reels)?$", RegexOptions.IgnoreCase)
            && !Regex.IsMatch(path.Split('/')[0], @"^(?:\.+|reels?|explore|accounts|stories|p|tv)$", RegexOptions.IgnoreCase))
        {
            site = "Instagram";
            normalized = "https://www.instagram.com/" + path.Split('/')[0] + "/reels/";
        }
        else if (IsSite(url, "facebook.com"))
        {
            site = "Facebook";
            var id = path.Equals("profile.php", StringComparison.OrdinalIgnoreCase)
                ? Regex.Match(url.Query, @"(?:^\?|&)id=(\d+)(?:&|$)", RegexOptions.IgnoreCase)
                : Regex.Match(path, @"^people/[^/]+/(\d+)(?:/reels)?$", RegexOptions.IgnoreCase);
            string page = path.Split('/')[0];
            if (id.Success)
                normalized = "https://www.facebook.com/profile.php?id=" + id.Groups[1].Value + "&sk=reels_tab";
            else if (Regex.IsMatch(path, @"^[A-Za-z0-9.]+(?:/reels)?$", RegexOptions.IgnoreCase) &&
                !Regex.IsMatch(page, @"^(?:\.+|reels?|watch|videos|groups|events|marketplace|share|login|profile\.php)$", RegexOptions.IgnoreCase))
                normalized = "https://www.facebook.com/" + page + "/reels/";
            else return null;
        }
        else return null;
        return new Uri(normalized);
    }

    private async Task ScanUploadsAsync()
    {
        if (uploadScan != null) { uploadScan.Cancel(); if (dateRequest != null) dateRequest.Cancel(); return; }
        string site;
        var target = ReadProfile(profile.Text, out site);
        scanDetails.Visible = false;
        scanError = null;
        if (target == null)
        {
            scanStatus.Text = "Enter a YouTube, TikTok, Instagram, or Facebook profile URL.";
            return;
        }
        if (dateRequest != null) dateRequest.Cancel();
        var dates = new System.Threading.CancellationTokenSource();
        dateRequest = dates;
        var pendingDates = new Queue<ListViewItem>();
        var workers = new List<Task>();
        stopDates.Visible = false;
        hasDuration = false;
        FitUploadColumns();
        allUploads.Clear();
        dateStatus.Text = "";
        bool browserReels = site == "Instagram" || site == "Facebook";
        finalizingReelTitles = browserReels;
        checkedUploads.Clear();
        uploadRows.Clear();
        uploadPage = 0;
        ShowUploadPage();
        var request = new System.Threading.CancellationTokenSource();
        uploadScan = request;
        profile.ReadOnly = true;
        scanUploads.Text = "Stop scan";
        scanStatus.Text = "Scanning " + site + "…";
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        bool skipped = false;
        using (var results = new BlockingCollection<string>(128))
        using (var refresh = new System.Windows.Forms.Timer { Interval = 75 })
        {
            Action<int> render = limit =>
            {
                if (IsDisposed || quitting || results.Count == 0) return;
                var rows = new List<ListViewItem>();
                string line;
                for (int index = 0; index < limit && results.TryTake(out line); index++)
                {
                    try
                    {
                        var item = serializer.Deserialize<Dictionary<string, object>>(line);
                        string message = Read(item, "status");
                        if (!String.IsNullOrEmpty(message))
                        {
                            scanStatus.Text = message;
                            continue;
                        }
                        var row = CreateUploadRow(item, target, site, seen);
                        if (row != null)
                        {
                            if (browserReels) row.Text = row.ToolTipText = "";
                            rows.Add(row);
                        }
                    }
                    catch (ArgumentException) { skipped = true; }
                    catch (InvalidOperationException) { skipped = true; }
                }
                if (rows.Count == 0) return;
                allUploads.AddRange(rows);
                if (!dates.IsCancellationRequested)
                {
                    foreach (var row in rows)
                    {
                        var media = (Media)row.Tag;
                        Tuple<DateTime, string> cached;
                        if (media.Uploaded.HasValue) continue;
                        if (knownDates.TryGetValue(media.Link, out cached))
                        {
                            if (row.SubItems[2].Text == "—") row.SubItems[2].Text = cached.Item2;
                            SetUploadDate(row, cached.Item1);
                        }
                        else pendingDates.Enqueue(row);
                    }
                    workers.RemoveAll(task => task.Status == TaskStatus.RanToCompletion);
                    while (workers.Count < 4 && pendingDates.Count > 0)
                        workers.Add(LookupDatesAsync(target, pendingDates, dates));
                    stopDates.Visible = workers.Any(task => !task.IsCompleted);
                }
                FilterUploads(false);
                scanStatus.Text = "Scanning " + site + " · " + allUploads.Count.ToString("N0") + " found…";
            };
            refresh.Tick += delegate { render(64); };
            refresh.Start();
            try
            {
                Action<string> receive = line =>
                {
                    if (line.StartsWith("{", StringComparison.Ordinal)) results.Add(line, request.Token);
                };
                if (browserReels) await RunReelsBrowserAsync(site, new[] { target.AbsoluteUri }, request.Token, receive);
                else await RunAsync(new[] { "--yes-playlist", "--flat-playlist", "--lazy-playlist",
                    "--dump-json", "--skip-download", "--no-abort-on-error", "--", target.AbsoluteUri },
                    null, request.Token, receive);
                render(128);
                scanStatus.Text = allUploads.Count == 0 ? "No uploads were listed by " + site + "."
                    : (skipped ? "Partial scan" : browserReels ? "Reels tab reached the bottom" : "Scan complete")
                        + " · " + allUploads.Count.ToString("N0") + (browserReels ? " Reels found" : " uploads");
            }
            catch (OperationCanceledException)
            {
                dates.Cancel();
                render(128);
                if (!IsDisposed) scanStatus.Text = "Scan stopped · " + allUploads.Count.ToString("N0") + " found";
            }
            catch (Exception e)
            {
                if (!IsDisposed && !quitting)
                {
                    render(128);
                    scanStatus.Text = allUploads.Count > 0
                        ? "Partial scan · " + allUploads.Count.ToString("N0") + " uploads"
                        : site + " scan failed.";
                    scanError = e.Message;
                    scanDetails.Visible = true;
                }
            }
            refresh.Stop();
            try
            {
                if (browserReels && !IsDisposed && !quitting)
                {
                    FinalizeReelTitles(allUploads);
                    FilterUploads(false);
                }
            }
            finally
            {
                uploadScan = null;
                finalizingReelTitles = false;
                request.Dispose();
                if (!IsDisposed)
                {
                    profile.ReadOnly = false;
                    scanUploads.Text = "Scan uploads";
                    UpdateUploadSelection();
                }
            }
        }
        try { await Task.WhenAll(workers); }
        finally
        {
            if (dateRequest == dates)
            {
                dateRequest = null;
                if (!IsDisposed) stopDates.Visible = false;
            }
            dates.Dispose();
        }
    }

    private void FitUploadColumns()
    {
        int duration = hasDuration ? (int)(Font.Height * 5.5) : 0;
        uploads.Columns[2].Width = duration;
        uploads.Columns[0].Width = Math.Max(140, uploads.ClientSize.Width - uploads.Columns[1].Width
            - uploads.Columns[3].Width - duration - SystemInformation.VerticalScrollBarWidth - 4);
    }

    private static DateTimePicker DateFilter(string label)
    {
        return new DateTimePicker { AccessibleName = label, Format = DateTimePickerFormat.Custom,
            CustomFormat = "MMM dd, yyyy", Width = 156, ShowCheckBox = true, Checked = false };
    }

    private void FilterUploads(bool resetPage)
    {
        bool durationVisible = allUploads.Any(row => row.SubItems[2].Text != "—");
        if (durationVisible != hasDuration)
        {
            hasDuration = durationVisible;
            FitUploadColumns();
        }
        var start = fromDate.Checked ? fromDate.Value.Date : DateTime.MinValue;
        var end = toDate.Checked ? toDate.Value.Date : DateTime.MaxValue;
        bool filter = fromDate.Checked || toDate.Checked;
        IEnumerable<ListViewItem> rows = allUploads;
        Func<ListViewItem, DateTime?> date = row => ((Media)row.Tag).Uploaded;
        if (filter) rows = rows.Where(row => date(row) >= start && date(row) <= end);
        if (dateOrder.SelectedIndex == 0) rows = rows.OrderByDescending(date);
        if (dateOrder.SelectedIndex == 1) rows = rows.OrderBy(row => date(row) ?? DateTime.MaxValue);
        uploadRows.Clear();
        uploadRows.AddRange(rows);
        checkedUploads.IntersectWith(uploadRows);
        uploadPage = resetPage ? 0 : Math.Min(uploadPage, Math.Max(0, (uploadRows.Count - 1) / UploadPageSize));
        int unknown = allUploads.Count(row => !date(row).HasValue);
        dateStatus.Text = start > end ? "Invalid date range" : uploadRows.Count + " shown" +
            (unknown == 0 ? "" : " · " + unknown + (filter ? " undated hidden" : " undated"));
        ShowUploadPage(!resetPage);
    }

    private void SetUploadDate(ListViewItem row, DateTime date)
    {
        var item = (Media)row.Tag;
        item.Uploaded = date;
        knownDates[item.Link] = Tuple.Create(date, row.SubItems[2].Text);
        row.SubItems[3].Text = date.ToString("MMM d, yyyy", CultureInfo.CurrentCulture);
    }

    // Workers share a queue on the UI thread. Only the external lookups overlap.
    private async Task LookupDatesAsync(Uri profileUrl, Queue<ListViewItem> pendingDates,
        System.Threading.CancellationTokenSource request)
    {
        while (pendingDates.Count > 0 && !request.IsCancellationRequested)
        {
            var row = pendingDates.Dequeue();
            var item = (Media)row.Tag;
            var link = new Uri(item.Link);
            if (!new[] { "youtube.com", "facebook.com", "instagram.com", "tiktok.com" }
                .Any(domain => IsSite(profileUrl, domain) && IsSite(link, domain))) continue;
            row.SubItems[3].Text = "Looking up…";
            string value = "";
            try
            {
                value = await RunAsync(new[] { "--skip-download", "--print", "%(upload_date)s|%(duration)s",
                    "--socket-timeout", "8", "--retries", "0", "--extractor-retries", "0",
                    "--", item.Link }, null, request.Token);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { row.ToolTipText = item.Title + " · " + ex.Message; }
            if (IsDisposed || quitting || dateRequest != request) return;
            if (request.IsCancellationRequested) { row.SubItems[3].Text = "—"; return; }
            var parts = value.Trim().Split('|');
            double seconds;
            if (parts.Length == 2 && Double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out seconds)
                && seconds > 0 && seconds < TimeSpan.MaxValue.TotalSeconds)
            {
                row.SubItems[2].Text = TimeSpan.FromSeconds(seconds).ToString(seconds >= 3600 ? @"h\:mm\:ss" : @"m\:ss");
                if (!hasDuration) { hasDuration = true; FitUploadColumns(); }
            }
            DateTime date;
            if (DateTime.TryParseExact(parts[0], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
            {
                SetUploadDate(row, date);
                FilterUploads(false);
            }
            else row.SubItems[3].Text = "Unavailable";
        }
        if (dateRequest == request && uploadScan != null && !IsDisposed && pendingDates.Count == 0
            && !allUploads.Any(r => r.SubItems[3].Text == "Looking up…")) stopDates.Visible = false;
    }

    private void ShowSessionSettings()
    {
        using (var dialog = new Form
        {
            Text = "Snatchr Settings", ClientSize = new Size(480, 170), BackColor = BackColor, AutoScaleMode = AutoScaleMode.Font,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            ShowInTaskbar = false, StartPosition = FormStartPosition.CenterParent, Font = Font
        })
        using (var refreshTimer = new Timer { Interval = 45000 })
        using (var closed = new System.Threading.CancellationTokenSource())
        {
            var content = new TableLayoutPanel { AutoScroll = true, Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 3, RowCount = 5 };
            content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            content.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            content.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            for (int row = 0; row < 5; row++) content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var heading = new Label { Text = "Browser sign-ins", AutoSize = true, Margin = new Padding(3, 3, 3, 9) };
            var status = new Label { AutoSize = true, MaximumSize = new Size(400, 0), Margin = new Padding(3, 8, 3, 0) };
            content.Controls.Add(heading, 0, 0);
            content.SetColumnSpan(heading, 3);
            content.Controls.Add(status, 0, 3);
            content.SetColumnSpan(status, 3);
            content.RowStyles[4].SizeType = SizeType.Absolute;
            content.RowStyles[4].Height = 54;
            var rowPanel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty };
            rowPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            rowPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            rowPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var counter = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, BackColor = Color.White };
            counter.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33));
            counter.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34));
            counter.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33));
            var less = new SoftButton { Text = "−", AccessibleName = "Decrease downloads", Dock = DockStyle.Fill, Margin = Padding.Empty };
            var more = new SoftButton { Text = "+", AccessibleName = "Increase downloads", Dock = DockStyle.Fill, Margin = Padding.Empty };
            var number = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Margin = Padding.Empty, AccessibleName = "Download limit" };
            var apply = new SoftButton { Text = "Apply", Size = new Size(84, 36), Anchor = AnchorStyles.Left };
            StyleButton(apply, Color.FromArgb(0, 97, 175), Color.White);
            foreach (var button in new[] { less, more }) StyleButton(button, Color.FromArgb(233, 242, 253), Color.FromArgb(0, 97, 175));
            int limit = maxDownloads;
            Action<int> setLimit = value =>
            {
                limit = Math.Max(5, Math.Min(10, value));
                number.Text = limit.ToString();
                less.Enabled = limit > 5;
                more.Enabled = limit < 10;
            };
            less.Click += delegate { setLimit(limit - 1); };
            more.Click += delegate { setLimit(limit + 1); };
            setLimit(limit);
            counter.Controls.Add(less, 0, 0);
            counter.Controls.Add(number, 1, 0);
            counter.Controls.Add(more, 2, 0);
            var frame = new RoundedFrame(counter, 10) { Size = new Size(126, 38), Padding = new Padding(3), Anchor = AnchorStyles.Left };
            rowPanel.Controls.Add(new Label { Text = "Concurrent downloads (5 to 10)", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
            rowPanel.Controls.Add(frame, 1, 0);
            rowPanel.Controls.Add(apply, 2, 0);
            content.Controls.Add(rowPanel, 0, 4);
            content.SetColumnSpan(rowPanel, 3);
            apply.Click += delegate
            {
                maxDownloads = limit;
                SaveSettings();
                StartAvailable();
                dialog.Close();
            };
            dialog.Controls.Add(content);
            var states = new Dictionary<string, Label>();
            var buttons = new Dictionary<string, Button>();
            var signInButtons = new Dictionary<string, Button>();
            bool busy = false;
            bool clearing = false;
            dialog.FormClosing += delegate(object sender, FormClosingEventArgs e) { if (clearing) e.Cancel = true; };
            dialog.FormClosed += delegate { refreshTimer.Stop(); closed.Cancel(); };

            Func<string, string[], Task<string>> browser = (site, command) => RunReelsBrowserAsync(site,
                command.Concat(new[] { "https://www." + site.ToLowerInvariant() + ".com/" }).ToArray(), closed.Token, null);
            Action updateActions = delegate
            {
                bool ready = !busy && uploadScan == null;
                foreach (var pair in buttons)
                    pair.Value.Enabled = ready && File.Exists(Path.Combine(ReelsProfileDirectory(pair.Key), "Local State"));
                foreach (var button in signInButtons.Values) button.Enabled = ready;
            };
            Func<Task> refresh = async delegate
            {
                if (busy) return;
                busy = true;
                updateActions();
                try
                {
                    foreach (var pair in states)
                    {
                        if (closed.IsCancellationRequested) return;
                        string site = pair.Key;
                        var label = pair.Value;
                        if (!File.Exists(Path.Combine(ReelsProfileDirectory(site), "Local State")))
                        {
                            label.Text = site + " · Signed out";
                            signInButtons[site].Visible = true;
                            continue;
                        }
                        if (uploadScan != null)
                        {
                            label.Text = site + " · Check paused";
                            continue;
                        }
                        label.Text = site + " · Checking…";
                        try
                        {
                            string state = (await browser(site, new[] { "--check-session" })).Trim();
                            if (closed.IsCancellationRequested) return;
                            label.Text = site + (state == "signed-in" ? " · Signed in" :
                                state == "signed-out" ? " · Signed out" : " · Status unavailable");
                            signInButtons[site].Visible = state != "signed-in";
                        }
                        catch (Exception)
                        {
                            if (closed.IsCancellationRequested) return;
                            label.Text = site + " · Status unavailable";
                            signInButtons[site].Visible = true;
                        }
                    }
                }
                finally
                {
                    busy = false;
                    if (!closed.IsCancellationRequested) updateActions();
                }
            };

            int siteRow = 1;
            foreach (string site in new[] { "Facebook", "Instagram" })
            {
                var state = new Label { Text = site + " · Checking…", AutoSize = true, Anchor = AnchorStyles.Left };
                var signIn = new SoftButton { Text = "Sign in", AccessibleName = "Sign in to " + site, AutoSize = true, Enabled = false };
                var clear = new SoftButton { Text = "Clear data", AccessibleName = "Clear " + site + " data", AutoSize = true, Enabled = false };
                StyleButton(signIn, Color.FromArgb(0, 97, 175), Color.White);
                StyleButton(clear, Color.White, ForeColor);
                content.Controls.Add(state, 0, siteRow);
                content.Controls.Add(signIn, 1, siteRow);
                content.Controls.Add(clear, 2, siteRow++);
                states.Add(site, state);
                buttons.Add(site, clear);
                signInButtons.Add(site, signIn);
                signIn.Click += async delegate
                {
                    if (busy || uploadScan != null) return;
                    busy = true;
                    updateActions();
                    status.Text = "Finish signing in to " + site + " in Chrome.";
                    try
                    {
                        await browser(site, new[] { "--sign-in" });
                        if (!closed.IsCancellationRequested) status.Text = "";
                    }
                    catch (Exception ex)
                    {
                        if (!closed.IsCancellationRequested) status.Text = ex.Message;
                    }
                    finally { busy = false; }
                    if (!closed.IsCancellationRequested) await refresh();
                };
                clear.Click += async delegate
                {
                    if (busy || uploadScan != null) return;
                    if (MessageBox.Show(dialog, "Remove " + site + " cookies and site storage from Snatchr’s Chrome profile?",
                        "Clear browser data", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                    busy = clearing = true;
                    updateActions();
                    status.Text = "Clearing " + site + " data…";
                    try
                    {
                        await browser(site, new[] { "--clear-session" });
                        state.Text = site + " · Signed out";
                        signIn.Visible = true;
                        status.Text = site + " data cleared.";
                    }
                    catch (Exception e) { status.Text = e.Message; }
                    finally
                    {
                        busy = clearing = false;
                        updateActions();
                    }
                };
            }
            dialog.Shown += async delegate { refreshTimer.Start(); await refresh(); };
            refreshTimer.Tick += async delegate { await refresh(); };
            dialog.ShowDialog(this);
        }
    }

    private static Task<string> RunReelsBrowserAsync(string site, string[] command, System.Threading.CancellationToken cancellation, Action<string> receive)
    {
        string deno = Path.Combine(Tools, "deno.exe");
        string scanner = Path.Combine(Tools, "browser-reels.cjs");
        if (!File.Exists(deno) || !File.Exists(scanner) ||
            !File.Exists(Path.Combine(Tools, "node_modules", "playwright-core", "package.json")))
            throw new FileNotFoundException("The portable Reels scanner is missing. Extract the complete Snatchr package again.");

        return RunToolAsync(deno, new[] { "run", "-A", "--no-config", "--node-modules-dir=manual", scanner,
            ReelsProfileDirectory(site) }.Concat(command), null, cancellation, receive);
    }

    private static string ReelsProfileDirectory(string site)
    {
        // Reuse the dedicated browser profile established during testing in this workspace.
        for (var parent = new DirectoryInfo(Root); parent != null; parent = parent.Parent)
        {
            string existing = Path.Combine(parent.FullName, "Repo", site.ToLowerInvariant() + "-session-test", "chrome-profile");
            if (File.Exists(Path.Combine(existing, "Local State"))) return existing;
        }

        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Snatchr", site + "Profile");
    }

    private static ListViewItem CreateUploadRow(Dictionary<string, object> item, Uri target, string site, HashSet<string> seen)
    {
        string id = Read(item, "id");
        string address = Read(item, "webpage_url");
        Uri link;
        if (!TryReadLink(address, out link) && !TryReadLink(Read(item, "url"), out link) &&
            (site != "YouTube" || !Regex.IsMatch(id, @"^[A-Za-z0-9_-]{11}$") ||
             !TryReadLink("https://www.youtube.com/watch?v=" + id, out link))) return null;
        if (Uri.Compare(link, target, UriComponents.PathAndQuery, UriFormat.SafeUnescaped, StringComparison.OrdinalIgnoreCase) == 0
            || !seen.Add(String.IsNullOrEmpty(id) ? link.AbsoluteUri : id)) return null;
        string title = Read(item, "title");
        string pageName = Read(item, "page_name");
        if (String.IsNullOrWhiteSpace(title))
            title = String.IsNullOrWhiteSpace(pageName) ? (id.Length > 0 ? id : link.AbsoluteUri) : "";
        if (title.Length > 0) title = UploadFileTitle(title);
        string state = Read(item, "live_status");
        string kind = state == "was_live" || state == "post_live" ? "Live replay"
            : state == "is_live" ? "Live" : state == "is_upcoming" ? "Upcoming"
            : link.AbsolutePath.StartsWith("/shorts/") ? "Short"
            : link.AbsolutePath.StartsWith("/reel/") ? "Reel" : "Video";
        double seconds = PositiveNumber(item, "duration");
        var duration = seconds > 0 && seconds < TimeSpan.MaxValue.TotalSeconds
            ? TimeSpan.FromSeconds(seconds).ToString(seconds >= 3600 ? @"h\:mm\:ss" : @"m\:ss") : "—";
        DateTime uploaded;
        string date = DateTime.TryParseExact(Read(item, "upload_date"), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out uploaded)
            ? uploaded.ToString("MMM d, yyyy", CultureInfo.CurrentCulture) : "—";
        return new ListViewItem(new[] { title, kind, duration, date })
        {
            Tag = new Media { Title = title, Link = link.AbsoluteUri,
                ReelPage = String.IsNullOrWhiteSpace(pageName) ? null : UploadFileTitle(pageName),
                Uploaded = uploaded == DateTime.MinValue ? (DateTime?)null : uploaded }, ToolTipText = title
        };
    }

    private static void FinalizeReelTitles(IEnumerable<ListViewItem> scanOrder)
    {
        var oldestFirst = scanOrder.Reverse().ToArray();
        var titles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < oldestFirst.Length; i++)
        {
            var row = oldestFirst[i];
            var reel = (Media)row.Tag;
            string fallback = (reel.ReelPage ?? "Reel") + " - #" + (i + 1).ToString(CultureInfo.InvariantCulture);
            string title = reel.Title;
            if (String.IsNullOrEmpty(title) || !titles.Add(title))
            {
                title = fallback;
                for (int suffix = 2; !titles.Add(title); suffix++)
                    title = fallback + " (" + suffix.ToString(CultureInfo.InvariantCulture) + ")";
            }
            row.Text = row.ToolTipText = reel.Title = title;
        }
    }

    private static string UploadFileTitle(string title)
    {
        var invalid = Path.GetInvalidFileNameChars();
        string safe = new string(title.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        if (safe.Length > 180) safe = safe.Substring(0, Char.IsHighSurrogate(safe[179]) ? 179 : 180);
        safe = safe.TrimEnd('.', ' ');
        if (safe.Length == 0) return "Upload";
        if (Regex.IsMatch(safe, @"^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³]) *(\.|$)", RegexOptions.IgnoreCase))
            return "_" + safe;
        return safe;
    }

    private void SubmitUploads(bool startNow)
    {
        if (finalizingReelTitles) return;
        var selected = uploadRows.Where(checkedUploads.Contains).ToArray();
        if (selected.Length == 0) return;
        string destination;
        HashSet<string> usedNames;
        try
        {
            destination = PrepareDestination();
            usedNames = UsedDownloadNames(destination);
        }
        catch (Exception e) { scanStatus.Text = e.Message; return; }
        int size = new[] { -1, 1080, 720, 0 }[uploadFormat.SelectedIndex];
        string label = uploadFormat.Text;
        var choice = new Choice(size, label, label, 0, true);
        foreach (var row in selected)
        {
            string title = EnqueueDownload((Media)row.Tag, choice, destination, startNow, usedNames);
            row.Text = row.ToolTipText = title;
        }
        checkedUploads.Clear();
        SetVisibleUploadChecks();
        UpdateUploadSelection();
        UpdateJobs();
        if (uploadScan == null)
            scanStatus.Text = selected.Length.ToString("N0") + (startNow ? " scheduled for download" : " added to queue");
        if (startNow) StartAvailable();
    }

    private string PrepareDestination()
    {
        if (String.IsNullOrWhiteSpace(folder.Text)) throw new InvalidOperationException("Choose a download folder in Single Link.");
        string destination = DownloadFolderPath(folder.Text);
        Directory.CreateDirectory(destination);
        CommitFolder();
        return destination;
    }

    private HashSet<string> UsedDownloadNames(string destination)
    {
        var names = new HashSet<string>(Directory.EnumerateFiles(destination).Select(Path.GetFileNameWithoutExtension),
            StringComparer.OrdinalIgnoreCase);
        foreach (var row in list.Items.Cast<ListViewItem>().Concat(downloads.Items.Cast<ListViewItem>()))
        {
            var job = (Download)row.Tag;
            if (String.Equals(job.Folder, destination, StringComparison.OrdinalIgnoreCase)) names.Add(job.Media.Title);
        }
        return names;
    }

    private string EnqueueDownload(Media source, Choice choice, string destination, bool startNow,
        HashSet<string> usedNames = null)
    {
        var names = usedNames ?? UsedDownloadNames(destination);
        string baseTitle = UploadFileTitle(source.Title);
        string title = baseTitle;
        for (int number = 2; !names.Add(title); number++)
            title = baseTitle + " (" + number.ToString(CultureInfo.InvariantCulture) + ")";
        var item = new Media { Title = title, Link = source.Link, Uploaded = source.Uploaded };
        var row = new ListViewItem(new[] { title, choice.ToString(), startNow ? "Up next" : "Waiting", "", "", "" });
        var job = new Download { Media = item, Choice = choice, Folder = destination, Row = row };
        row.Tag = job;
        row.ToolTipText = item.Title;
        row.UseItemStyleForSubItems = false;
        row.SubItems[5].ForeColor = Color.FromArgb(0, 97, 175);
        list.Items.Add(row);
        if (startNow) next.Enqueue(job);
        else pending.Enqueue(job);
        return title;
    }

    private void Submit(bool startNow)
    {
        if (selectedChoice == null || media == null) return;
        string destination;
        try
        {
            destination = PrepareDestination();
            EnqueueDownload(media, selectedChoice, destination, startNow);
        }
        catch (Exception e) { status.Text = e.Message; return; }

        list.Items[list.Items.Count - 1].EnsureVisible();

        url.Clear();
        url.Focus();
        UpdateJobs();
        SetStatus(startNow ? "Download scheduled." : "Added to the queue.", false);
        if (startNow) StartAvailable();
    }

    private void DownloadAll()
    {
        while (pending.Count > 0)
        {
            var job = pending.Dequeue();
            job.Row.SubItems[2].Text = "Scheduled";
            scheduled.Enqueue(job);
        }
        UpdateJobs();
        StartAvailable();
    }

    // All queue and row mutations run on the window thread.
    private Download TakeReady(Queue<Download> queue)
    {
        for (int i = queue.Count; i > 0; i--)
        {
            var job = queue.Dequeue();
            if (!running.Any(other => other.Media.Link == job.Media.Link &&
                String.Equals(other.Folder, job.Folder, StringComparison.OrdinalIgnoreCase))) return job;
            queue.Enqueue(job);
        }
        return null;
    }

    private void StartAvailable()
    {
        while (running.Count < maxDownloads)
        {
            var job = TakeReady(next) ?? TakeReady(scheduled);
            if (job == null) break;
            running.Add(job);
            job.Cancel = new System.Threading.CancellationTokenSource();
            job.Row.Remove();
            job.Row.SubItems[2].Text = "Preparing…";
            job.Row.SubItems[5].Text = "Cancel";
            downloads.Items.Insert(0, job.Row);
            RunDownload(job);
        }
        UpdateJobs();
    }

    private async void RunDownload(Download job)
    {
        var request = job.Cancel;
        var fields = job.Row.SubItems;
        try
        {
            await Task.Yield();
            await RunAsync(DownloadArguments(job), new Progress<string>(line =>
            {
                if (job.Cancel != request || request.IsCancellationRequested || !line.StartsWith("PROGRESS:")) return;
                var parts = line.Substring(9).Split('|');
                if (parts.Length != 4) return;
                for (int i = 0; i < 3; i++) fields[i + 2].Text = parts[i].Trim();
                Double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out job.Speed);
                UpdateHeading();
            }), request.Token);
            job.Completed = true;
            clearDone.Enabled = true;
            fields[2].Text = "Completed";
        }
        catch (OperationCanceledException) { fields[2].Text = "Canceled"; }
        catch (Exception e)
        {
            fields[2].Text = "Failed";
            job.Row.ToolTipText = e.Message;
        }
        finally
        {
            fields[3].Text = fields[4].Text = "";
            fields[5].Text = job.Completed ? "Folder" : "Retry";
            job.Speed = 0;
            job.Cancel = null;
            request.Dispose();
            running.Remove(job);
            StartAvailable();
        }
    }

    private static IEnumerable<string> DownloadArguments(Download job)
    {
        string filename = job.Media.Title.Replace("%", "%%");
        var args = new List<string> {
            "--newline", "--progress", "--progress-delta", "0.3", "--color", "never", "--progress-template", "download:PROGRESS:%(progress._percent_str)s|%(progress._speed_str)s|%(progress._eta_str)s|%(progress.speed)s",
            "--windows-filenames", "--no-overwrites", "-P", job.Folder,
            "-o", filename + ".%(ext)s"
        };
        if (job.Choice.Size == 0)
            args.AddRange(new[] { "-f", "bestaudio/best", "-x", "--audio-format", "mp3", "--audio-quality", "0" });
        else if (job.Choice.Preferred)
        {
            string sort = job.Choice.Size < 0 ? "res" : "res:" + job.Choice.Size.ToString(CultureInfo.InvariantCulture);
            args.AddRange(new[] { "-f", "bv*+ba/b", "-S", sort + ",vcodec:h264,acodec:aac",
                "--merge-output-format", "mp4", "--remux-video", "mp4" });
        }
        else
        {
            string size = job.Choice.Size.ToString(CultureInfo.InvariantCulture);
            string landscape = "[height=" + size + "][width>=?" + size + "]";
            string portrait = "[width=" + size + "][height>=?" + size + "]";
            args.AddRange(new[] {
                "-f", "bv" + landscape + "+ba/bv" + portrait + "+ba/b" + landscape + "/b" + portrait
                    + "/bv" + landscape + "/bv" + portrait,
                "-S", "vcodec:h264,acodec:aac", "--merge-output-format", "mp4", "--remux-video", "mp4"
            });
        }
        args.AddRange(new[] { "--", job.Media.Link });
        return args;
    }

    private static async Task<string> RunAsync(IEnumerable<string> arguments, IProgress<string> progress,
        System.Threading.CancellationToken cancellation = default(System.Threading.CancellationToken), Action<string> profileOutput = null)
    {
        var bundled = Path.Combine(Tools, "yt-dlp.exe");

        var args = new List<string>();

        if (!File.Exists(bundled)) throw new FileNotFoundException("The portable yt-dlp engine is missing.");

        if (profileOutput == null) args.AddRange(new[] { "--no-playlist", "--playlist-items", "1" });
        args.AddRange(new[] { "--ignore-config", "--no-cache-dir",
            "--socket-timeout", "20", "--encoding", "utf-8", "--ffmpeg-location", Tools });
        var deno = Path.Combine(Tools, "deno.exe");

        if (File.Exists(deno)) args.AddRange(new[] { "--js-runtimes", "deno:" + deno });

        args.AddRange(arguments);
        return await RunToolAsync(bundled, args, progress, cancellation, profileOutput);
    }

    private static async Task<string> RunToolAsync(string executable, IEnumerable<string> arguments, IProgress<string> progress,
        System.Threading.CancellationToken cancellation, Action<string> profileOutput)
    {
        using (var process = new Process())
        {
            process.StartInfo = new ProcessStartInfo(executable, String.Join(" ", arguments.Select(Quote)))
            {
                WorkingDirectory = Root,
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            cancellation.ThrowIfCancellationRequested();
            using (var job = CreateJobObject(IntPtr.Zero, null))
            {
                process.Start();
                bool joinedJob = !job.IsInvalid && AssignProcessToJobObject(job, process.Handle);
                var stopped = new TaskCompletionSource<bool>();
                using (cancellation.Register(delegate
                {
                    Task.Run(delegate
                    {
                        try { StopProcessTree(process, joinedJob ? job : null); }
                        finally { stopped.TrySetResult(true); }
                    });
                }))
                {
                    var output = profileOutput == null ? ReadOutputAsync(process.StandardOutput, progress)
                        : Task.Run(() => ReadOutputAsync(process.StandardOutput, progress, profileOutput));
                    var errors = process.StandardError.ReadToEndAsync();
                    var streams = Task.WhenAll(output, errors);
                    await Task.WhenAny(streams, stopped.Task);
                    if (!cancellation.IsCancellationRequested)
                    {
                        await streams;
                        await Task.Run(() => process.WaitForExit());
                    }
                    if (cancellation.IsCancellationRequested)
                    {
                        await stopped.Task;
                        if (profileOutput != null)
                        {
                            try { await streams; }
                            catch (OperationCanceledException) { }
                        }
                        cancellation.ThrowIfCancellationRequested();
                    }
                    if (process.ExitCode != 0 || profileOutput != null)
                    {
                        string message = errors.Result.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                            .LastOrDefault(line => line.StartsWith("ERROR:", StringComparison.Ordinal));
                        if (message != null || process.ExitCode != 0)
                            throw new InvalidOperationException(message ?? "The downloader failed with exit code " + process.ExitCode + ".");
                    }
                    return output.Result;
                }
            }
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateJobObject(IntPtr attributes, string name);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool AssignProcessToJobObject(Microsoft.Win32.SafeHandles.SafeFileHandle job, IntPtr process);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool TerminateJobObject(Microsoft.Win32.SafeHandles.SafeFileHandle job, uint exitCode);

    private static void StopProcessTree(Process process, Microsoft.Win32.SafeHandles.SafeFileHandle job)
    {
        if (job != null && TerminateJobObject(job, 1))
        {
            process.WaitForExit();
            return;
        }
        try
        {
            if (process.HasExited) return;
            var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "taskkill.exe"), "/PID " + process.Id + " /T /F")
            {
                UseShellExecute = false, CreateNoWindow = true
            };
            using (var stop = Process.Start(info))
                stop.WaitForExit(3000);
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }

        try
        {
            if (!process.HasExited) process.Kill();
            process.WaitForExit();
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    private static async Task<string> ReadOutputAsync(StreamReader reader, IProgress<string> progress, Action<string> profileOutput = null)
    {
        if (progress == null && profileOutput == null) return await reader.ReadToEndAsync().ConfigureAwait(false);
        Action<string> report = profileOutput ?? progress.Report;
        string line;
        while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) != null) report(line);
        return "";
    }

    private static string Quote(string value)
    {
        return "\"" + Regex.Replace(value, @"(\\*)(""|$)", match =>
            new string('\\', match.Groups[1].Length * 2) + (match.Groups[2].Length == 0 ? "" : "\\\"")) + "\"";
    }

    private static string Read(Dictionary<string, object> item, string key)
    {
        object value;
        return item.TryGetValue(key, out value) ? Convert.ToString(value, CultureInfo.InvariantCulture) : "";
    }

    private sealed class Choice
    {
        public readonly int Size;
        public readonly string ButtonLabel;
        private readonly string label;
        public readonly double EstimatedBytes;
        public readonly bool Preferred;
        public Choice(int size, string buttonLabel, string label, double estimatedBytes, bool preferred = false)
        {
            Size = size;
            ButtonLabel = buttonLabel;
            EstimatedBytes = estimatedBytes;
            Preferred = preferred;
            this.label = label;
        }
        public override string ToString() { return label; }
    }

    private sealed class Media { public string Title, Link, ReelPage; public DateTime? Uploaded; }
    private sealed class Download { public Media Media; public Choice Choice; public string Folder; public ListViewItem Row; public bool Completed; public double Speed; public System.Threading.CancellationTokenSource Cancel; }
}

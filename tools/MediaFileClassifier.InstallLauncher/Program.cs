using System.Diagnostics;

namespace MediaFileClassifier.InstallLauncher;

/// <summary>
/// Asks where to install, then runs the Setup.exe beside this file with <c>--installto</c> (MFC-1159, D831, D856).
/// <c>--folder &lt;path&gt;</c> skips the dialog; every other argument (such as <c>--silent</c>) goes on to Setup.exe.
/// </summary>
internal static class Program
{
    private const string Title = "Media File Classifier setup";

    [STAThread]
    private static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        string? folder = null;
        var extra = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--folder", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                folder = args[++i];
            }
            else
            {
                extra.Add(args[i]);
            }
        }

        var setup = FindSetup();
        if (setup is null)
        {
            Show("Setup.exe wasn't found next to this program. Unzip the whole download into one folder and run this again.");
            return 2;
        }

        var protectedFolders = InstallFolderRules.ProtectedFolders(Environment.GetEnvironmentVariable);
        InstallFolderRules.Result result;
        if (folder is null)
        {
            var defaultFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MediaFileClassifier.App");
            using var dialog = new FolderForm(defaultFolder, protectedFolders);
            if (dialog.ShowDialog() != DialogResult.OK)
            {
                return 1;
            }

            result = new InstallFolderRules.Result(dialog.SelectedFolder, null);
        }
        else
        {
            result = Check(folder, protectedFolders);
            if (!result.IsValid)
            {
                Show(result.Error!);
                return 3;
            }
        }

        var start = new ProcessStartInfo(setup, InstallFolderRules.BuildSetupArguments(result.Folder!, extra))
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(setup)!,
        };
        try
        {
            using var process = Process.Start(start);
            return 0;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Show("Setup couldn't be started: " + ex.Message);
            return 4;
        }
    }

    /// <summary>The rules, plus what only the disk can tell: the path isn't a file and the user can create folders there.</summary>
    internal static InstallFolderRules.Result Check(string text, IReadOnlyList<string> protectedFolders)
    {
        var result = InstallFolderRules.Validate(text, protectedFolders, ListEntries);
        if (!result.IsValid)
        {
            return result;
        }

        if (File.Exists(result.Folder))
        {
            return new InstallFolderRules.Result(null, "That path is a file, not a folder.");
        }

        return CanWrite(result.Folder!)
            ? result
            : new InstallFolderRules.Result(null, "You can't create folders there without administrator rights. Choose a folder in your own user folder or on another drive.");
    }

    internal static IReadOnlyList<string>? ListEntries(string folder)
    {
        try
        {
            return Directory.Exists(folder)
                ? Directory.GetFileSystemEntries(folder).Select(entry => Path.GetFileName(entry)).ToList()
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Whether the user can create things in the folder or, when it doesn't exist yet, in the nearest folder that does. A probe subfolder is made and removed again.</summary>
    internal static bool CanWrite(string folder)
    {
        var existing = folder;
        while (!string.IsNullOrEmpty(existing) && !Directory.Exists(existing))
        {
            existing = Path.GetDirectoryName(existing);
        }

        if (string.IsNullOrEmpty(existing))
        {
            return false;
        }

        var probe = Path.Combine(existing, ".mfc-write-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(probe);
            Directory.Delete(probe, false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string? FindSetup()
    {
        var own = Process.GetCurrentProcess().MainModule?.FileName;
        var directory = Path.GetDirectoryName(own) ?? AppDomain.CurrentDomain.BaseDirectory;
        var candidates = Directory.GetFiles(directory, "*-Setup.exe")
            .Where(file => !string.Equals(file, own, StringComparison.OrdinalIgnoreCase))
            .ToList();
        return candidates.Count == 1 ? candidates[0] : null;
    }

    private static void Show(string text) =>
        MessageBox.Show(text, Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);

    private sealed class FolderForm : Form
    {
        private readonly IReadOnlyList<string> protectedFolders;

        public FolderForm(string defaultFolder, IReadOnlyList<string> protectedFolders)
        {
            this.protectedFolders = protectedFolders;
            Text = Title;
            AutoScaleMode = AutoScaleMode.Dpi;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(560, 170);
            var box = new TextBox { Dock = DockStyle.Fill, Text = defaultFolder };

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 4, Padding = new Padding(14) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var intro = new Label
            {
                Text = "Install Media File Classifier into this folder. Uninstalling deletes the whole folder, so choose one that holds nothing else (Browse adds a MediaFileClassifier folder of its own). No administrator rights are needed.",
                AutoSize = true,
                MaximumSize = new Size(530, 0),
            };
            layout.Controls.Add(intro, 0, 0);
            layout.SetColumnSpan(intro, 2);
            layout.Controls.Add(box, 0, 1);
            var browse = new Button { Text = "Browse…", AutoSize = true };
            browse.Click += (_, _) => Browse(box);
            layout.Controls.Add(browse, 1, 1);
            var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill };
            var install = new Button { Text = "Install", AutoSize = true };
            install.Click += (_, _) => Accept(box.Text);
            var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(install);
            layout.Controls.Add(buttons, 0, 3);
            layout.SetColumnSpan(buttons, 2);
            Controls.Add(layout);
            AcceptButton = install;
            CancelButton = cancel;
        }

        public string? SelectedFolder { get; private set; }

        private void Browse(TextBox box)
        {
            using var picker = new FolderBrowserDialog { Description = "Choose where to put the MediaFileClassifier folder", ShowNewFolderButton = true };
            if (picker.ShowDialog(this) == DialogResult.OK)
            {
                box.Text = InstallFolderRules.FromBrowse(picker.SelectedPath);
            }
        }

        private void Accept(string text)
        {
            var result = Check(text, protectedFolders);
            if (!result.IsValid)
            {
                MessageBox.Show(this, result.Error, Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            SelectedFolder = result.Folder;
            DialogResult = DialogResult.OK;
        }
    }
}

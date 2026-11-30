using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CmlLib.Core;
using CmlLib.Core.Auth;
using CmlLib.Core.ProcessBuilder;

namespace WinterClient;

public partial class MainWindow : Window
{
    static readonly string Root = OperatingSystem.IsMacOS()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support", "wintermc")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".wintermc");
    static readonly string GameDir = Path.Combine(Root, "game");

    readonly MinecraftLauncher launcher = new(new MinecraftPath(GameDir));
    readonly Random rng = new();
    readonly List<TextBlock> flakes = new();
    bool busy;
    MSession? session;

    public MainWindow()
    {
        InitializeComponent();
        RamSlider.ValueChanged += (_, _) => RamText.Text = $"{(int)RamSlider.Value} GB memory";
        launcher.FileProgressChanged += (_, a) => Dispatcher.UIThread.Post(() =>
        {
            if (a.TotalTasks > 0) Bar.Value = 100.0 * a.ProgressedTasks / a.TotalTasks;
            Status("Downloading " + a.Name);
        });
        Loaded += async (_, _) =>
        {
            InitSnow();
            RefreshModText();
            await LoadVersions();
        };
    }

    void Status(string text) => StatusText.Text = text;

    async Task LoadVersions()
    {
        try
        {
            Status("Loading versions...");
            var all = await launcher.GetAllVersionsAsync();
            var names = all
                .Where(v => string.Equals(Convert.ToString(v.Type), "release", StringComparison.OrdinalIgnoreCase))
                .Select(v => v.Name)
                .ToList();
            try { var sup = await Fabric.SupportedGameVersionsAsync(); var fl = names.Where(sup.Contains).ToList(); if (fl.Count > 0) names = fl; } catch { }
            VersionBox.ItemsSource = names;
            VersionBox.SelectedIndex = 0;
            Status("Ready");
        }
        catch
        {
            Status("Could not load versions. Check your internet.");
        }
    }

    async void Login_Click(object? s, RoutedEventArgs e)
    {
        LoginBtn.IsEnabled = false;
        Status("Opening Microsoft sign-in in your browser...");
        try
        {
            session = await MicrosoftAuth.LoginAsync((code, url) =>
            {
                AccText.Text = "Code: " + code;
                Status($"Go to {url} and enter the code {code}");
                try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
            });
            AccText.Text = session.Username ?? "Signed in";
            LoginBtn.Content = "Switch account";
            Status("Signed in as " + session.Username);
        }
        catch (Exception ex)
        {
            session = null;
            Status("Login failed: " + ex.Message);
        }
        finally
        {
            LoginBtn.IsEnabled = true;
        }
    }

    void PlayBtn_Enter(object? s, PointerEventArgs e) => PlayBtn.Background = new SolidColorBrush(Color.FromRgb(0x7A, 0xC6, 0xFF));
    void PlayBtn_Leave(object? s, PointerEventArgs e) => PlayBtn.Background = new SolidColorBrush(Color.FromRgb(0x4D, 0xB2, 0xFF));

    async void Play_Click(object? s, PointerReleasedEventArgs e)
    {
        if (busy) return;
        if (VersionBox.SelectedItem is not string ver) { Status("Pick a version first."); return; }
        if (session == null) { Status("Sign in with Microsoft first."); return; }

        busy = true;
        PlayText.Text = "LAUNCHING...";
        Bar.Value = 0;
        try
        {
            Theme.Install(GameDir);
            Status("Installing Fabric...");
            var fabricId = await Fabric.InstallAsync(ver, GameDir);
            Status("Syncing mods...");
            await ModSync.SyncAsync(GameDir, Status);
            await launcher.GetAllVersionsAsync();
            await launcher.InstallAsync(fabricId);
            Status("Starting Minecraft...");
            var process = await launcher.BuildProcessAsync(fabricId, new MLaunchOption
            {
                Session = session,
                MaximumRamMb = (int)RamSlider.Value * 1024
            });
            process.Start();
            Bar.Value = 100;
            Status("Minecraft started!");
        }
        catch (Exception ex)
        {
            Status("Error: " + ex.Message);
        }
        finally
        {
            busy = false;
            PlayText.Text = "PLAY";
        }
    }

    async void RefreshModText()
    {
        ModText.Text = "Loading mods...";
        try
        {
            var l = await ModSync.ListRemoteAsync();
            ModText.Text = l.Count == 0 ? "No mods published yet." : "Published mods:\n" + string.Join("\n", l.Select(m => "- " + m.Name));
        }
        catch (Exception ex) { ModText.Text = "Could not load mods: " + ex.Message; }
    }

    void AdminOpen_Click(object? s, PointerReleasedEventArgs e)
    {
        CodeBox.Text = "";
        CodeError.Text = "";
        AdminLogin.IsVisible = true;
        AdminTools.IsVisible = false;
        AdminPanel.IsVisible = true;
    }

    void AdminUnlock_Click(object? s, RoutedEventArgs e)
    {
        if (Security.CheckAdmin(CodeBox.Text, out var adminMsg))
        {
            AdminLogin.IsVisible = false;
            AdminTools.IsVisible = true;
            RefreshModText();
        }
        else CodeError.Text = adminMsg;
    }

    void AdminClose_Click(object? s, RoutedEventArgs e) => AdminPanel.IsVisible = false;

    async void ChooseMod_Click(object? s, RoutedEventArgs e)
    {
        var token = (TokenBox.Text ?? "").Trim();
        if (token.Length == 0) { ModText.Text = "Paste your GitHub token first."; return; }
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("Minecraft mod") { Patterns = new[] { "*.jar" } } }
        });
        if (files.Count == 0) return;
        var path = files[0].TryGetLocalPath();
        if (path == null) return;
        if (!Security.IsValidJar(path, out var jarErr)) { ModText.Text = "Rejected: " + jarErr; return; }
        ModText.Text = "Publishing for everyone...";
        try { await ModSync.PublishAsync(token, path); RefreshModText(); }
        catch (Exception ex) { ModText.Text = "Publish failed: " + ex.Message; }
    }

    async void RemoveMod_Click(object? s, RoutedEventArgs e)
    {
        var token = (TokenBox.Text ?? "").Trim();
        if (token.Length == 0) { ModText.Text = "Paste your GitHub token first."; return; }
        ModText.Text = "Removing mods for everyone...";
        try { await ModSync.RemoveAllAsync(token); RefreshModText(); }
        catch (Exception ex) { ModText.Text = "Remove failed: " + ex.Message; }
    }

    void InitSnow()
    {
        for (int i = 0; i < 45; i++)
        {
            var t = new TextBlock
            {
                Text = "❄",
                FontSize = rng.Next(8, 20),
                Foreground = new SolidColorBrush(Color.FromArgb((byte)rng.Next(40, 140), 200, 225, 255))
            };
            Canvas.SetLeft(t, rng.Next(0, 700));
            Canvas.SetTop(t, rng.Next(0, 540));
            Snow.Children.Add(t);
            flakes.Add(t);
        }
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        timer.Tick += (_, _) =>
        {
            foreach (var f in flakes)
            {
                var y = Canvas.GetTop(f) + 1 + f.FontSize / 8;
                if (y > 560) { y = -20; Canvas.SetLeft(f, rng.Next(0, 700)); }
                Canvas.SetTop(f, y);
            }
        };
        timer.Start();
    }
}

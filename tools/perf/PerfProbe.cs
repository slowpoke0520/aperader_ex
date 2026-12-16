// Compiled only in the exported copy by Measure-Dev28.ps1. No startup or external provider calls.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ApeRadar.History;
using ApeRadar.Models;
using ApeRadar.Services;
using ApeRadar.Utils;
using ApeRadar.ViewModels;
using Microsoft.Data.Sqlite;
using Settings = ApeRadar.Properties.Settings;

namespace ApeRadar;

internal static class PerfProbe
{
    internal sealed class Phase
    {
        public int Calls;
        public double Ms;
    }

    internal sealed class Sample
    {
        public string Scenario = "";
        public int Index, LayoutEvents, ColumnEvents, LoadedRows, UnloadedRows, UiScans, WorkerScans;
        public double SyncMs, InputMs = -1, IdleMs, GapMs, UiKB, ThroughIdleKB;
        public Dictionary<string,Phase> Paths = new();
        internal bool TickPending;
        internal DispatcherFrame? Frame;
    }

    private static Sample? measuring;
    private static readonly List<Sample> samples = new();
    private static readonly List<Sample> flows = new();
    private static readonly List<object> windows = new();
    private static readonly List<object> costs = new();
    private static readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
    private static readonly Process process = Process.GetCurrentProcess();
    internal static string Output = "";
    internal static int N, TimerTicks, Dirs;

    // Inclusive times. Async Tick/Session wall time can include waiting for other work.
    internal readonly struct Region(string name, Sample? sample) : IDisposable
    {
        private readonly long start = Stopwatch.GetTimestamp();
        public void Dispose()
        {
            if (sample == null) return;
            if (!sample.Paths.TryGetValue(name, out var p)) sample.Paths[name] = p = new();
            p.Ms += Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            p.Calls++;
            if (name is "Tick" or "Manual")
            {
                sample.TickPending = false;
                if (sample.Frame != null) sample.Frame.Continue = false;
            }
        }
    }

    internal static Region Enter(string name)
    {
        if ((name is "Tick" or "Manual") && measuring != null) measuring.TickPending = true;
        if (name == "Scan" && measuring is { } sample)
        {
            if (ui.CheckAccess()) sample.UiScans++;
            else sample.WorkerScans++;
        }
        return new Region(name, measuring);
    }

    internal static void Drain() => ui.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    internal static void AutoCancel(ConfigWindow dialog)
    {
        dialog.ShowActivated = dialog.ShowInTaskbar = false;
        dialog.WindowStartupLocation = WindowStartupLocation.Manual;
        dialog.Left = dialog.Top = -20000;
        dialog.Loaded += (_,_) => dialog.Dispatcher.InvokeAsync(() =>
            dialog.BtnCancel.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)),
            DispatcherPriority.Loaded);
    }

    internal static void Require(bool ok, string why)
    {
        if (!ok) throw new InvalidOperationException(why);
    }

    internal static void Snapshot(FrameworkElement view, string name)
    {
        var image = new RenderTargetBitmap((int)view.ActualWidth,(int)view.ActualHeight,96,96,PixelFormats.Pbgra32);
        image.Render(view);
        PngBitmapEncoder encoder = new();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using FileStream file = File.Create(Path.Combine(Output,name+".png"));
        encoder.Save(file);
    }

    internal static void Watch(MainWindow w, DataGrid a, DataGrid b)
    {
        w.LayoutUpdated += (_, _) => { if (measuring != null) measuring.LayoutEvents++; };
        foreach (var grid in new[] { w.DataGridAlliesList, w.DataGridEnemiesList, w.DashboardView.AlliesGrid, w.DashboardView.EnemiesGrid })
            grid.Columns.CollectionChanged += (_, _) => { if (measuring != null) measuring.ColumnEvents++; };
        foreach (var grid in new[] { a, b })
        {
            grid.LoadingRow += (_,_) => { if (measuring != null) measuring.LoadedRows++; };
            grid.UnloadingRow += (_,_) => { if (measuring != null) measuring.UnloadedRows++; };
            var sv = Descendant<ScrollViewer>(grid);
            windows.Add(new { grid.Name, w.ActualWidth, w.ActualHeight, Dpi = VisualTreeHelper.GetDpi(w).PixelsPerInchX,
                grid.EnableRowVirtualization, grid.EnableColumnVirtualization, Virtual = VirtualizingPanel.GetIsVirtualizing(grid),
                Mode = VirtualizingPanel.GetVirtualizationMode(grid).ToString(), sv?.CanContentScroll,
                Items = grid.Items.Count, Realized = Enumerable.Range(0,grid.Items.Count).Count(i => grid.ItemContainerGenerator.ContainerFromIndex(i) != null) });
            Require(grid.Items.Count == 12 && grid.IsVisible && grid.ItemContainerGenerator.ContainerFromIndex(0) != null,
                "Roster rows were not realized in " + grid.Name);
        }
    }

    internal static T? Descendant<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); ++i)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T t) return t;
            if (Descendant<T>(child) is { } nested) return nested;
        }
        return null;
    }

    private static Sample Once(string name, int index, Action<int> action, double gap = 0)
    {
        var s = new Sample { Scenario=name, Index=index, GapMs=gap };
        measuring = s;
        long start = 0;
        ui.InvokeAsync(() => s.InputMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds, DispatcherPriority.Input);
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        start = Stopwatch.GetTimestamp();
        action(index);
        s.SyncMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        s.UiKB = (GC.GetAllocatedBytesForCurrentThread() - bytes) / 1024d;
        if (s.TickPending)
        {
            // Pump continuations without spinning or blocking the UI while a scan is off-thread.
            s.Frame = new DispatcherFrame();
            DispatcherTimer timeout = new() { Interval = TimeSpan.FromSeconds(20) };
            timeout.Tick += (_, _) => s.Frame.Continue = false;
            timeout.Start();
            Dispatcher.PushFrame(s.Frame);
            timeout.Stop();
            s.Frame = null;
            Require(!s.TickPending, "Tick timeout");
        }
        Drain();
        s.IdleMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        s.ThroughIdleKB = (GC.GetAllocatedBytesForCurrentThread() - bytes) / 1024d;
        measuring = null;
        Require(s.InputMs >= 0, "Input sentinel did not run");
        if (index >= 0) samples.Add(s);
        return s;
    }

    // Single-shot routing assertions stay separate from the timed workload distributions.
    internal static void CheckFlow(string name, Action action) =>
        flows.Add(Once(name, -1, _ => action()));

    internal static void Run(string name, Action<int> action)
    {
        Console.WriteLine($"{DateTime.UtcNow:O} {name}");
        for (int i = -4; i < 0; ++i) Once(name,i,action);
        var wall = Stopwatch.StartNew();
        var cpu = process.TotalProcessorTime;
        int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
        for (int i = 0; i < N; ++i) Once(name,i,action);
        process.Refresh();
        costs.Add(new { Scenario = name, WallMs = wall.Elapsed.TotalMilliseconds,
            CpuMs = (process.TotalProcessorTime-cpu).TotalMilliseconds, process.WorkingSet64, process.PrivateMemorySize64,
            Gen0=GC.CollectionCount(0)-g0, Gen1=GC.CollectionCount(1)-g1, Gen2=GC.CollectionCount(2)-g2 });
    }

    internal static void Clock(Action<int> action)
    {
        if (TimerTicks == 0) return;
        Console.WriteLine("Clock.1s " + TimerTicks);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        DispatcherFrame frame = new();
        int i = 0;
        long last = Stopwatch.GetTimestamp();
        timer.Tick += (_, _) =>
        {
            long now = Stopwatch.GetTimestamp();
            double gap = Stopwatch.GetElapsedTime(last,now).TotalMilliseconds;
            last = now;
            Once("Clock.1s",i++,action,gap);
            if (i == TimerTicks) { timer.Stop(); frame.Continue = false; }
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static double Q(IEnumerable<double> data, int percent)
    {
        double[] a = data.Order().ToArray();
        return Math.Round(a[(int)Math.Ceiling(a.Length * percent / 100.0)-1],4);
    }

    private static void Save()
    {
        var json = new JsonSerializerOptions { IncludeFields=true, WriteIndented=true };
        File.WriteAllText(Path.Combine(Output,"samples.json"),JsonSerializer.Serialize(samples,json));
        File.WriteAllText(Path.Combine(Output,"flow.json"),JsonSerializer.Serialize(flows,json));
        File.WriteAllText(Path.Combine(Output,"environment.json"),JsonSerializer.Serialize(new
        {
            Runtime=Environment.Version.ToString(), Started=process.StartTime.ToUniversalTime(), RenderTier=RenderCapability.Tier >> 16,
            process.PeakWorkingSet64, windows, costs
        },json));
        using var summary = File.CreateText(Path.Combine(Output,"summary.csv"));
        using var paths = File.CreateText(Path.Combine(Output,"paths.csv"));
        summary.WriteLine("scenario,n,sync50,sync95,sync99,syncMax,input50,input95,inputMax,idle50,idle95,idleMax,uiKB50,uiKB95,layoutEvents,columnEvents,inputOver16ms,inputOver50ms,gap95,idleKB50,loadedRows,unloadedRows");
        paths.WriteLine("scenario,method,samples,calls,callsPerSample,ms50,ms95,msMax");
        foreach (var group in samples.GroupBy(s=>s.Scenario))
        {
            var sync=group.Select(s=>s.SyncMs);
            var input=group.Select(s=>s.InputMs);
            var idle=group.Select(s=>s.IdleMs);
            summary.WriteLine(string.Join(",",group.Key,group.Count(),Q(sync,50),Q(sync,95),Q(sync,99),Q(sync,100),
                Q(input,50),Q(input,95),Q(input,100),Q(idle,50),Q(idle,95),Q(idle,100),Q(group.Select(s=>s.UiKB),50),
                Q(group.Select(s=>s.UiKB),95),group.Sum(s=>s.LayoutEvents),group.Sum(s=>s.ColumnEvents),
                input.Count(v=>v>16.67),input.Count(v=>v>50),Q(group.Select(s=>s.GapMs),95),Q(group.Select(s=>s.ThroughIdleKB),50),
                group.Sum(s=>s.LoadedRows),group.Sum(s=>s.UnloadedRows)));
            foreach (var method in group.SelectMany(s=>s.Paths.Keys).Distinct().Order())
            {
                var ms = group.Select(s=>s.Paths.GetValueOrDefault(method)?.Ms ?? 0);
                int calls = group.Sum(s=>s.Paths.GetValueOrDefault(method)?.Calls ?? 0);
                paths.WriteLine(string.Join(",",group.Key,method,group.Count(),calls,Math.Round((double)calls/group.Count(),3),
                    Q(ms,50),Q(ms,95),Q(ms,100)));
            }
        }
    }

    // The synthetic current session lets the real 30th tick read and aggregate non-empty data.
    private static void Seed(SqliteHistoryRepository db)
    {
        using SqliteConnection connection = new($"Data Source={db.DatabasePath}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT OR IGNORE INTO BattleSessions(Id,Server,AccountId,AccountName,StartedAt,EndedAt)
              VALUES(1,'ASIA','1','Sample',$date,$date);
            WITH RECURSIVE series(n) AS (SELECT 1 UNION ALL SELECT n+1 FROM series WHERE n<12)
            INSERT OR IGNORE INTO Battles(SessionId,BattleKey,StartedAt,Server,Mode,MapName,AccountId,AccountName,ShipId,ShipName,
              Result,WinCount,Damage,Frags,BattleCount,Source,Completeness,UpdatedAt)
              SELECT 1,'game-'||n,$date,'ASIA','RandomBattle','Map','1','Sample','101','Sample',0,n%2,90000,1,1,0,0,$date FROM series;
            """;
        command.Parameters.AddWithValue("$date", new DateTime(2026,1,1,0,0,0,DateTimeKind.Utc).ToString("O"));
        command.ExecuteNonQuery();
    }

    [STAThread]
    public static int Main(string[] args)
    {
        Output = args[0];
        try
        {
            N=int.Parse(args[1]); TimerTicks=int.Parse(args[2]); Dirs=int.Parse(args[3]);
            Directory.SetCurrentDirectory(AppContext.BaseDirectory);
            Settings.Default.SettingsSaving += (_, e) => e.Cancel = true;
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-CN");
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(ui));
            Application app = new() { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add(LanguageExt.GetResourceDictionaryByLanguage(Language.ZH_CN));
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/ApeRadar;component/Resources/Styles/ModernLight.xaml",UriKind.Relative) });
            ShipInfoUtils.ReadShipInfoFile(@"Resources\Json\ships.json");
            PRUtils.LoadExpectedValues(@"Resources\Json\expected_values.json");
            LogUtils.SetLogLevel(log4net.Core.Level.Info);
            SqliteHistoryRepository db = new(Path.Combine(AppContext.BaseDirectory,"probe-history.db"));
            Task.Run(() => db.InitializeAsync()).GetAwaiter().GetResult();
            Seed(db);
            HistoryAnalysisService analysis = new();
            HistoryServices services = new(db,analysis,new SessionAnalysisService(analysis),new ImprovementInsightService(analysis),
                () => new BattleTrackingCoordinator(db,new ReplayMonitor(db,new NodsoftReplayParserAdapter()),new TrackedPlayerStatsProvider()));
            try
            {
                foreach (string style in new[] { "Dashboard","Legacy" })
                    MainWindow.Profile(services,style);
                Save();
            }
            finally
            {
                services.DisposeAsync().AsTask().GetAwaiter().GetResult();
                app.Shutdown();
            }
            return 0;
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(Output,"error.txt"),ex.ToString());
            Console.Error.WriteLine(ex);
            return 1;
        }
    }
}

partial class MainWindow
{
    private static Battlefield Fixture(int seed)
    {
        var ids = ((Newtonsoft.Json.Linq.JObject)ShipInfoUtils.ShipInfo!["ships"]!).Properties()
            .Where(p => (int)p.Value["tier"]! >= 6).Take(32).Select(p => p.Name).ToArray();
        var players = Enumerable.Range(0,24).Select(i => new Player("Sample" + i + "-" + seed, Server.ASIA,
            i == 0 ? "0" : i < 12 ? "1" : "2", ids[i+seed])
        {
            ID=(1000+i+seed*100).ToString(), Battles=5000+i+seed*50, AccountWinrate=.45+i*.006+seed*.04, WeightedWinrate=.46+i*.005+seed*.03,
            AvgExpPerBattle=1700+i+seed, PR=1000+50*i+seed*30, ShipBattles=i==1 ? 1 : 150+i+seed*30, ShipWinrate=.48+i*.003+seed*.05,
            ShipAvgDmgPerBattle=86000+i*100+seed*500, ShipAvgExpPerBattle=1600+i+seed, ShipPR=1300+10*i+seed*40,
            TierBattles=800+i, TierWinrate=.53, TierPR=1400, IsCustomMarked=i==2, Note=i==2 ? "Sample note" : ""
        }).ToList();
        return new Battlefield("RandomBattle",new DateTimeOffset(2026,1,1,0,0,0,TimeSpan.Zero),players);
    }

    internal static void Profile(HistoryServices services, string style)
    {
        var settings = Settings.Default;
        settings.MainInterfaceStyle=style;
        settings.Language="ZH_CN";
        settings.GamePath="";
        settings.OutputTextAutoCopy=false;
        settings.OutputTextUnlock=false;
        settings.EnemiesDisplayMirrored=false;
        settings.PlayerListSortBy=0;
        settings.AccountWinrateVisibility=settings.ShipWinrateVisibility=settings.ShipAvgDmgVisibility=0;
        settings.PRVisibility=settings.WeightedWinrateVisibility=0;
        settings.ShipAvgExpVisibility=settings.AccountAvgExpVisibility=2;
        settings.ShowAccountRosterColumn=settings.ShowShipRosterColumn=settings.ShowPerformanceRosterColumn=true;
        settings.ShowTierPerformanceStats=false;
        var fixtures = new[] { Fixture(0),Fixture(1) };
        MainWindow w = new(services,initializeRuntime:false)
        {
            WindowState=WindowState.Normal, WindowStartupLocation=WindowStartupLocation.Manual,
            Left=-20000, Top=-20000, Width=1440, Height=920, ShowInTaskbar=false, ShowActivated=false
        };
        bool dash=style=="Dashboard";
        try
        {
            w.SwitchLanguage(Models.Language.ZH_CN);
            w.RefreshDataGridColumns(false);
            w.Show();
            PerfProbe.Drain();
            w.ApplyBattlefieldToUI(fixtures[0]);
            PerfProbe.Drain();
            DataGrid a=dash ? w.DashboardView.AlliesGrid : w.DataGridAlliesList;
            DataGrid b=dash ? w.DashboardView.EnemiesGrid : w.DataGridEnemiesList;
            PerfProbe.Watch(w,a,b);
            PerfProbe.Snapshot(w,style+"-first");
            void Run(string name, Action<int> f) => PerfProbe.Run(style+"."+name,f);
            Run("Apply", i=>w.ApplyBattlefieldToUI(fixtures[i & 1]));
            var battle=(Battlefield)w.DataContext;
            string displayed=dash ? w.DashboardView.DashboardOutputText.Text : w.TxtOutputText.Text;
            PerfProbe.Require(displayed==TextUtils.GenerateGeneralStatisticsOutputText(battle),"Output changed");
            PerfProbe.Require((dash ? w.DashboardView.DashboardWinrateChart : w.WinrateChart).Series.Count()==2 &&
                (dash ? w.DashboardView.DashboardKdeChart : w.KDEChart).Series.Count()==2, "Missing chart data");
            PerfProbe.Require(a.Items.Count==12 && b.Items.Count==12,"Lost players");
            PerfProbe.Snapshot(w,style+"-updated");
            Run("Resize",i =>
            {
                int step = (i+40) % 20;
                w.Width=960+Math.Min(step,20-step)*56;
                w.Height=700+Math.Min(step,20-step)*24;
            });
            w.Width=1440; w.Height=920;
            PerfProbe.Drain();
            Run("CancelSettings", _=>w.OpenSettings(SettingsDestination.General));
            Run("SameColumns", _=>w.RefreshDataGridColumns(false));
            if (!dash)
            {
                Run("Mirror", i=>w.RefreshDataGridColumns((i & 1)==0));
                w.RefreshDataGridColumns(false);
                PerfProbe.Drain();
            }
            Run("Language",i=>
            {
                settings.Language=(i&1)==0 ? "EN_US" : "ZH_CN";
                w.SwitchLanguage(LanguageExt.GetLanguageByName(settings.Language));
            });
            settings.Language="ZH_CN";
            w.SwitchLanguage(Models.Language.ZH_CN);
            PerfProbe.Drain();
            w.CheckRosterTransitions(fixtures,a,b,dash);
            if (dash)
            {
                w.dashboard.SetFilter(true,DashboardRosterFilter.Marked);
                PerfProbe.Drain();
                PerfProbe.Require(a.Items.Count==1 && b.Items.Count==12, "Filter mismatch");
                w.dashboard.SetFilter(true,DashboardRosterFilter.All);
                w.dashboard.SetSortMode(6);
                PerfProbe.Drain();
                PerfProbe.Require(a.Items.Count==12 && w.dashboard.Allies[0].Player.Battles==5011,"Sort mismatch");
                w.ApplyBattlefieldToUI(fixtures[1],false);
                w.ApplyBattlefieldToUI(fixtures[0],true);
                PerfProbe.Drain();
                PerfProbe.Require(w.dashboard.Allies.Count==12 && w.dashboard.Enemies.Count==12, "Missing updated roster");
                w.ProfileTimer();
            }
            else
            {
                w.Width=800;
                settings.ShowTierPerformanceStats=true;
                w.RefreshDataGridColumns(false);
                PerfProbe.Drain();
                var scroll=PerfProbe.Descendant<ScrollViewer>(b)!;
                PerfProbe.Require(scroll.ScrollableWidth>0,"Narrow fixture must overflow");
                scroll.ScrollToRightEnd();
                PerfProbe.Drain();
                PerfProbe.Require(scroll.HorizontalOffset>0,"Scroll test did not move");
                w.RefreshDataGridColumns(true);
                PerfProbe.Drain();
                PerfProbe.Require(a.Columns.Select(c=>c.SortMemberPath).SequenceEqual(b.Columns.OrderByDescending(c=>c.DisplayIndex).Select(c=>c.SortMemberPath))
                    && ((DataGridTemplateColumn)b.Columns.Single(c=>c.SortMemberPath=="Player")).CellTemplate==w.FindResource("RosterPlayerTemplateMirrored")
                    && a.Columns.Any(c=>c.SortMemberPath=="Tier") && scroll.HorizontalOffset==0,"Mirror, tier or scroll reset failed");
                PerfProbe.Snapshot(w,"Legacy-mirrored");
                settings.ShowShipRosterColumn=false;
                w.RefreshDataGridColumns(false);
                PerfProbe.Drain();
                PerfProbe.Require(!a.Columns.Concat(b.Columns).Any(c=>c.SortMemberPath=="Ship"),"Column visibility mismatch");
            }
            w.CheckArrival(style);
        }
        finally { w.Close(); PerfProbe.Drain(); }
    }

    private void CheckRosterTransitions(Battlefield[] fixtures, DataGrid a, DataGrid b, bool dash)
    {
        var initial = fixtures[0];
        var players = initial.Allies.Concat(initial.Enemies)
            .Select(p => new Player(p.Name, p.Server, p.Relation, p.ShipID)).ToList();
        ApplyRosterMetadata(new RosterLoadMetadata("RandomBattle",initial.BattleStartTime,"Map",Server.ASIA,APIType.VORTEX,players));
        PerfProbe.Drain();
        if (dash) PerfProbe.Require(dashboard.Allies.All(row=>row.IsLoading), "Loading row mismatch");
        foreach (int count in new[] { 12, 7, 12 })
        {
            Battlefield f = count == 12 ? initial : new Battlefield("RandomBattle", initial.BattleStartTime,
                fixtures[1].Allies.Take(count).Concat(fixtures[1].Enemies.Take(count)).ToList());
            ApplyBattlefieldToUI(f);
            RosterStatus.Set(RosterLoadState.Complete, FindResource("RosterStatusComplete") as string ?? "Complete");
            PerfProbe.Drain();
            foreach (var (grid,team) in new[] { (a,f.Allies),(b,f.Enemies) })
            {
                var actual = grid.Items.Cast<object>().Select(row => row is DashboardPlayerRowViewModel d
                    ? d.Player : ((PlayerRosterRowViewModel)row).Player).ToArray();
                PerfProbe.Require(actual.Length == count && actual.ToHashSet().SetEquals(team),"Stale or missing player");
                var first = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
                PerfProbe.Require(ReferenceEquals(first.DataContext,grid.Items[0]),"Stale row context");
                if (!dash)
                {
                    var group=PerfProbe.Descendant<Controls.PlayerMetricGroup>(first)!;
                    var items=PerfProbe.Descendant<ItemsControl>(group)!;
                    var metrics=(RosterMetricColumnViewModel)group.DataContext;
                    PerfProbe.Require(items.Items.Cast<MetricItemViewModel>().SequenceEqual(metrics.Items),"Stale metric values");
                }
            }
        }
        if (dash) return;
        foreach (int sort in new[] { 6,7 })
        {
            Settings.Default.PlayerListSortBy=sort;
            RefreshPlayerList();
            foreach (var f in fixtures.Reverse())
            {
                ApplyBattlefieldToUI(f);
                PerfProbe.Drain();
                var battles=a.Items.Cast<PlayerRosterRowViewModel>().Select(r=>r.Player.Battles).ToArray();
                PerfProbe.Require(battles.SequenceEqual(sort==6 ? battles.OrderDescending() : battles.Order()),"Stale sort");
            }
        }
        Settings.Default.PlayerListSortBy=0;
        RefreshPlayerList();
        PerfProbe.Drain();
    }

    // Exercise the real scanner, parser, coordinator, UI and relative-file writes.
    // The provider supplies synthetic statistics after metadata has reached the dispatcher.
    private sealed class OfflineStats : IPlayerStatsProviderResolver, IPlayerStatsProvider
    {
        public APIType Type => APIType.VORTEX;
        public IPlayerStatsProvider Resolve(BattleRosterRequest request) => this;
        public async Task<ApiResult<List<Player>>> LoadAsync(BattleRosterRequest request,
            int relationFilter, Server server, string? forcedPlayerId, CancellationToken token)
        {
            using var phase = PerfProbe.Enter("OfflineStats");
            await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            token.ThrowIfCancellationRequested();
            var data = Fixture(1);
            return ApiResult<List<Player>>.Success(data.Allies.Concat(data.Enemies).ToList());
        }
    }

    private void CheckArrival(string style)
    {
        var settings = Settings.Default;
        settings.GamePath=Path.Combine(AppContext.BaseDirectory,"arrival",style);
        settings.Server="ASIA";
        settings.SecondaryServerEnabled=false;
        settings.APITypeSelection="VORTEX";
        settings.YuyukoAPIPushEnabled=false;
        settings.MaximumRetryAttemptsOnError=0;
        NotificationMessageUtils.InitializeNotificationMessageDataGrid(DataGridNotificationMessages);
        var folder=Directory.CreateDirectory(Path.Combine(settings.GamePath,"replays","nested"));
        string file=Path.Combine(folder.FullName,"tempArenaInfo.json");
        var fixture=Fixture(1);
        var vehicles=fixture.Allies.Concat(fixture.Enemies).Select((p,i) =>
            new { id=101+i, name=p.Name, relation=p.Relation, shipId=p.ShipID }).ToArray();
        File.WriteAllText(file,JsonSerializer.Serialize(new { arenaUniqueId="offline-"+style, matchGroup="training",
            dateTime="01.01.2026 01:00:00",mapName="ocean",playerName="Sample0-1",vehicles }));
        File.SetLastWriteTimeUtc(file,new DateTime(2026,1,style=="Dashboard"?1:2,0,0,0,DateTimeKind.Utc));
        sessionSummaryTicks=0;
        long generation=rosterUiGeneration;
        PerfProbe.CheckFlow(style+".NewFile",() => Timer_Tick(this,EventArgs.Empty));
        PerfProbe.Require(rosterUiGeneration==generation+1 && currentBattleFilename==file &&
            DataContext is Battlefield loaded && loaded.Allies.Count==12 && loaded.Enemies.Count==12 &&
            loaded.Allies.Concat(loaded.Enemies).All(p=>p.Battles>=5050),"New file did not reach final UI");
        var before=DataContext;
        PerfProbe.CheckFlow(style+".Unchanged",() => Timer_Tick(this,EventArgs.Empty));
        PerfProbe.Require(rosterUiGeneration==generation+1 && ReferenceEquals(DataContext,before),"Unchanged file reloaded");
        PerfProbe.CheckFlow(style+".Manual",() => BtnRefresh_Click(this,new RoutedEventArgs()));
        PerfProbe.Require(rosterUiGeneration==generation+2 && !ReferenceEquals(DataContext,before) &&
            DataContext is Battlefield fresh && fresh.Enemies.Count==12 &&
            fresh.Enemies.All(p=>p.Battles>=5050) && BtnRefresh.IsEnabled, "Manual refresh failed");
        settings.GamePath="";
        NotificationMessageUtils.NotificationMessageCollection.Clear();
        PerfProbe.Drain();
    }

    private void ProfileTimer()
    {
        var settings = Settings.Default;
        string flat=Path.Combine(AppContext.BaseDirectory,"flat");
        string tree=Path.Combine(AppContext.BaseDirectory,"tree");
        Directory.CreateDirectory(Path.Combine(flat,"replays"));
        for (int i=0;i<PerfProbe.Dirs;i++) Directory.CreateDirectory(Path.Combine(tree,"replays",i.ToString()));
        void Tick(int i) { sessionSummaryTicks=0; Timer_Tick(this,EventArgs.Empty); }
        settings.GamePath="";
        PerfProbe.Run("Poll.NoPath",Tick);
        settings.GamePath=flat;
        PerfProbe.Run("Poll.Flat",Tick);
        settings.GamePath=tree;
        PerfProbe.Run("Poll.Tree",Tick);
        settings.GamePath=flat;
        PerfProbe.Run("Poll.Session30", _=> { sessionSummaryTicks=29; Timer_Tick(this, EventArgs.Empty); });
        PerfProbe.Require(TxtMainSessionBattles.Text=="12", "Session was not read from the synthetic database");
        sessionSummaryTicks=0;
        PerfProbe.Clock(_=>Timer_Tick(this,EventArgs.Empty));
        PerfProbe.Require(rosterUiGeneration==0, "Unexpected roster load while idle");
        PerfProbe.Require(sessionSummaryTicks==PerfProbe.TimerTicks%30,"Unexpected session cadence");
        settings.GamePath="";
    }
}

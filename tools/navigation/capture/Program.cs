using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using System.Diagnostics;
using System.Globalization;
using HavenStudio;
using HavenStudio.Editors.Navigation;
using HavenStudio.Extensions;
using HavenStudio.Formats.Nv2;
using HavenStudio.Formats.Zon;

if (args.Length != 3 || !Enum.TryParse<Endianness>(args[1], true, out var endian))
{
    Console.Error.WriteLine("Usage: NavigationCapture <stage directory> <Little|Big> <output directory>");
    return 2;
}
CaptureApp.Stage = Path.GetFullPath(args[0]);
CaptureApp.Output = Path.GetFullPath(args[2]);
Directory.CreateDirectory(CaptureApp.Output);
EndianBinaryReader.DefaultEndianness = endian;
using var log = new StreamWriter(Path.Combine(CaptureApp.Output, "capture.log")) { AutoFlush = true };
Console.SetOut(log);
AppBuilder.Configure<CaptureApp>().UsePlatformDetect().WithInterFont().StartWithClassicDesktopLifetime([]);
return CaptureApp.Failed ? 1 : 0;

public sealed class CaptureApp : HavenStudio.App
{
    public static string Stage = string.Empty;
    public static string Output = string.Empty;
    public static bool Failed;
    public override void OnFrameworkInitializationCompleted()
    {
        base.OnFrameworkInitializationCompleted();
        var desktop = (IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!;
        var window = desktop.MainWindow!;
        window.Title = "Haven navigation validation";
        window.Width = 1600; window.Height = 1000;
        window.Opened += async (_, _) =>
        {
            try
            {
                var vm = (MainWindowViewModel)window.DataContext!;
                await vm.LoadFromFolderAsync(Stage);
                vm.MapEditor.NavigationVisible = true;
                vm.MapEditor.CollisionVisible = true;
                vm.CollisionEditor.WireframeMode = true;
                vm.MapEditor.EffectsVisible = false;
                var nav = vm.MapEditor.NavigationEditor;
                var items = Walk(nav.Outline).ToArray();
                var nodeItem = items.FirstOrDefault(i => i.Entity is ZonNode { NodeId: 90 }) ??
                    items.FirstOrDefault(i => i.Entity is ZonNode);
                if (nodeItem?.Entity is ZonNode node)
                {
                    var session = (ZonDocumentSession)nav.Outline.First(i => i.Entity is ZonDocumentSession).Entity!;
                    byte[] before = session.Snapshot();
                    nav.Selected = nodeItem;
                    nav.X = (node.Position.X + 1).ToString("R", CultureInfo.InvariantCulture);
                    nav.ApplyNode();
                    if (!session.IsDirty || !vm.MapEditor.CanUndo) throw new InvalidOperationException("GUI node edit was not recorded.");
                    vm.MapEditor.Undo();
                    if (!before.AsSpan().SequenceEqual(session.Snapshot()) || session.IsDirty) throw new InvalidOperationException("GUI undo did not restore source bytes.");
                    vm.MapEditor.Redo();
                    if (!session.IsDirty) throw new InvalidOperationException("GUI redo did not restore the edit.");
                    vm.MapEditor.Undo();
                    Console.Error.WriteLine("GUI node edit / undo / redo: passed; no file saved.");
                    vm.MapEditor.CollisionVisible = false;
                    vm.MapEditor.NavigationShowNv2 = false;
                    nav.Selected = nodeItem;
                    await Task.Delay(600);
                    nav.Focus();
                    await Task.Delay(1200);
                    var control = vm.SceneHost.ViewportControl;
                    var center = new Point(control.Bounds.Width / 2, control.Bounds.Height / 2);
                    var end = new Point(center.X + 24, center.Y);
                    vm.MapEditor.PointerPressed(center, control);
                    vm.MapEditor.PointerMoved(end, control, false);
                    if (session.IsDirty) throw new InvalidOperationException("Drag preview changed serialized content.");
                    vm.MapEditor.CancelManipulation();
                    if (!before.AsSpan().SequenceEqual(session.Snapshot())) throw new InvalidOperationException("Cancel changed source bytes.");
                    vm.MapEditor.PointerPressed(center, control);
                    vm.MapEditor.PointerMoved(end, control, false);
                    vm.MapEditor.PointerReleased(end, control, false);
                    if (!session.IsDirty) throw new InvalidOperationException("Viewport drag did not commit a navigation edit.");
                    vm.MapEditor.Undo();
                    if (!before.AsSpan().SequenceEqual(session.Snapshot())) throw new InvalidOperationException("Drag undo did not restore source bytes.");
                    Console.Error.WriteLine("GUI viewport picking / drag preview / cancel / committed drag / undo: passed.");
                    vm.MapEditor.CollisionVisible = true;
                    vm.MapEditor.NavigationShowNv2 = true;
                }
                await Task.Delay(1200);
                vm.MapEditor.FocusNavigation();
                await Task.Delay(1200);
                await Capture("overview.png");
                var portalItem = items.Where(i => i.Entity is Nv2Portal p && p.HalfWidth is > 500 and < 2500 && p.Height is > 100 and < 5000)
                    .OrderBy(i =>
                    {
                        var p = ((Nv2Portal)i.Entity!).Position;
                        var target = nodeItem?.Entity is ZonNode n ? n.Position : default;
                        return Math.Pow(p.X - target.X, 2) + Math.Pow(p.Y - target.Y, 2) + Math.Pow(p.Z - target.Z, 2);
                    }).FirstOrDefault();
                if (portalItem != null)
                {
                    nav.Selected = portalItem;
                    nav.IsolateSelection();
                    vm.MapEditor.NavigationShowZon = false;
                    vm.MapEditor.NavigationShowExtents = true;
                    await Task.Delay(1000);
                    nav.Focus();
                    await Task.Delay(1200);
                    await Capture("portal.png");
                }
                Console.Error.WriteLine(vm.MapEditor.NavigationSummary);
                Console.Error.WriteLine("GUI captures: " + Output);

                async Task Capture(string name)
                {
                    var start = new ProcessStartInfo("import") { UseShellExecute = false };
                    start.ArgumentList.Add("-window"); start.ArgumentList.Add(window.TryGetPlatformHandle()!.Handle.ToString());
                    start.ArgumentList.Add(Path.Combine(Output, name));
                    using var capture = Process.Start(start)!;
                    await capture.WaitForExitAsync();
                    if (capture.ExitCode != 0) throw new InvalidOperationException("ImageMagick window capture failed.");
                }
            }
            catch (Exception e) { Failed = true; Console.Error.WriteLine(e); }
            finally
            {
                if (window.DataContext is MainWindowViewModel vm) vm.MapEditor.NavigationEditor.Discard();
                desktop.Shutdown();
            }
        };
    }
    private static IEnumerable<NavigationOutlineItem> Walk(IEnumerable<NavigationOutlineItem> items)
    {
        foreach (var item in items) { yield return item; foreach (var child in Walk(item.Children)) yield return child; }
    }
}

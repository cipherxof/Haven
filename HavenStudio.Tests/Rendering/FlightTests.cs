using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia3DControl;
using Avalonia3DControl.Core;
using Avalonia3DControl.Core.Cameras;
using Avalonia3DControl.Core.Input;
using HavenStudio.Services.Game;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;

namespace HavenStudio.Tests.Rendering;

public sealed class FlightTests
{
    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);
    private readonly Clock _clock = new();
    private readonly FlightKeys _keys;

    public FlightTests() => _keys = new FlightKeys(_clock);

    [Theory]
    [InlineData(5)]
    [InlineData(60)]
    [InlineData(240)]
    public void The_way_depends_on_the_time_and_not_on_the_frames(int frames)
    {
        _keys.Press(Key.W, KeyModifiers.None);

        AssertWay(new Vector3(0, 0, 1), Fly(Second, frames));

        _keys.Release(Key.W, KeyModifiers.None);
        AssertWay(Vector3.Zero, Fly(Second, frames));
    }

    [Fact]
    public void A_repeated_key_changes_nothing()
    {
        _keys.Press(Key.W, KeyModifiers.None);
        var way = Vector3.Zero;
        for (var repeat = 0; repeat < 10; repeat++)
        {
            way += Fly(Second / 10, 6);
            // X11 can report a held key as one that is released and pressed again.
            _keys.Release(Key.W, KeyModifiers.None);
            _keys.Press(Key.W, KeyModifiers.None);
        }

        AssertWay(new Vector3(0, 0, 1), way);
    }

    [Fact]
    public void A_key_that_is_released_before_the_next_frame_still_counts()
    {
        _keys.Press(Key.E, KeyModifiers.None);
        _clock.Now += Second / 10;
        _keys.Release(Key.E, KeyModifiers.None);
        _clock.Now += Second / 10;

        AssertWay(new Vector3(0, 0.1f, 0), _keys.TakeWay());
        AssertWay(Vector3.Zero, _keys.TakeWay());
    }

    [Fact]
    public void Two_directions_are_not_faster_than_one()
    {
        _keys.Press(Key.W, KeyModifiers.None);
        _keys.Press(Key.Up, KeyModifiers.None);
        _keys.Press(Key.A, KeyModifiers.None);

        AssertWay(new Vector3(-1, 0, 1).Normalized(), Fly(Second, 60));

        // Opposite keys cancel out, and what is left goes on.
        _keys.Press(Key.Right, KeyModifiers.None);
        AssertWay(new Vector3(0, 0, 1), Fly(Second, 60));
        _keys.Press(Key.S, KeyModifiers.None);
        Assert.False(_keys.IsFlying);
        _keys.Release(Key.Right, KeyModifiers.None);
        AssertWay(new Vector3(-1, 0, 0), Fly(Second, 60));
    }

    [Fact]
    public void Shift_flies_faster_while_it_is_held()
    {
        _keys.Press(Key.D, KeyModifiers.None);
        // Not every system counts Shift itself as one of its modifiers.
        _keys.Press(Key.LeftShift, KeyModifiers.None);
        AssertWay(new Vector3(FlightKeys.FastFactor, 0, 0), Fly(Second, 60));

        _keys.Press(Key.D, KeyModifiers.Shift);
        AssertWay(new Vector3(FlightKeys.FastFactor, 0, 0), Fly(Second, 60));

        _keys.Release(Key.LeftShift, KeyModifiers.Shift);
        AssertWay(new Vector3(1, 0, 0), Fly(Second, 60));
    }

    [Fact]
    public void The_camera_does_not_jump_after_a_long_frame()
    {
        _keys.Press(Key.W, KeyModifiers.None);

        AssertWay(new Vector3(0, 0, (float)FlightKeys.LongestStep.TotalSeconds), Fly(10 * Second, 1));
    }

    [Fact]
    public void The_camera_flies_where_it_looks()
    {
        var camera = new EditorCameraController(new Scene3D());
        camera.SetSpeedScale(10);
        camera.SetPosition(Vector3.Zero);
        camera.LookAt(new Vector3(0, 0, -1));

        camera.HandleFly(new Vector3(0, 0, 1));
        AssertPosition(new Vector3(0, 0, -50000), camera.Position);
        camera.HandleFly(new Vector3(0.5f, 0, -1));
        AssertPosition(new Vector3(25000, 0, 0), camera.Position);
        camera.HandleFly(new Vector3(-0.5f, 0.1f, 0));
        AssertPosition(new Vector3(0, 5000, 0), camera.Position);
    }

    [Fact]
    public void The_viewport_takes_letters_but_no_shortcuts()
    {
        var viewport = new OpenGL3DControl { AllowHotkeys = true };

        Assert.True(Press(viewport, Key.W));
        Assert.True(Press(viewport, Key.D, KeyModifiers.Shift));
        Assert.True(viewport.IsFlying);
        Assert.False(Press(viewport, Key.V));
        Assert.True(viewport.IsFlying);

        foreach (var modifier in new[] { KeyModifiers.Control, KeyModifiers.Alt, KeyModifiers.Meta })
        {
            Press(viewport, Key.W);
            Assert.True(viewport.IsFlying);
            Assert.False(Press(viewport, Key.S, modifier));
            Assert.False(viewport.IsFlying);
        }
    }

    [Fact]
    public void Everything_that_takes_the_keyboard_away_ends_the_flight()
    {
        var viewport = new OpenGL3DControl { AllowHotkeys = true };

        AssertEnds(() => Send(viewport, InputElement.KeyUpEvent, Key.W));
        AssertEnds(() => viewport.RaiseEvent(new RoutedEventArgs(InputElement.LostFocusEvent)));
        AssertEnds(() => Press(viewport, Key.LeftCtrl));
        // The window has handled the shortcut before the viewport gets it.
        AssertEnds(() => viewport.RaiseEvent(new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent, Key = Key.K, KeyModifiers = KeyModifiers.Control, Handled = true
        }));
        AssertEnds(() => viewport.AllowHotkeys = false);
        Assert.False(Press(viewport, Key.W));
        Assert.False(viewport.IsFlying);

        void AssertEnds(Action action)
        {
            Press(viewport, Key.W);
            Assert.True(viewport.IsFlying);
            action();
            Assert.False(viewport.IsFlying);
        }
    }

    [Fact]
    public void The_wheel_zooms_and_with_the_right_button_it_changes_the_speed()
    {
        var camera = new EditorCameraController(new Scene3D());
        using var input = new EditorInputHandler(camera);
        var notches = new List<float>();
        input.FlySpeedTurned += notches.Add;
        var start = camera.Position;

        Turn(RawInputModifiers.RightMouseButton, 1);
        Turn(RawInputModifiers.RightMouseButton, -2);
        Assert.Equal([1, -2], notches);
        Assert.Equal(start, camera.Position);

        Turn(RawInputModifiers.None, 1);
        Assert.Equal(2, notches.Count);
        Assert.NotEqual(start, camera.Position);

        void Turn(RawInputModifiers buttons, double delta) => input.HandlePointerWheelChanged(new PointerWheelEventArgs(
            new Border(), new Pointer(0, PointerType.Mouse, true), new Border(), default, 0,
            new PointerPointProperties(buttons, PointerUpdateKind.Other), KeyModifiers.None, new Avalonia.Vector(0, delta)));
    }

    [Fact]
    public void The_speed_has_limits_and_finds_back_to_the_usual_one()
    {
        var viewport = new OpenGL3DControl();
        viewport.ChangeFlySpeed(2);
        Assert.Equal(1.5625f, viewport.FlySpeed, 0.0001f);

        viewport.ChangeFlySpeed(100);
        Assert.Equal(OpenGL3DControl.FastestFlySpeed, viewport.FlySpeed);
        viewport.ChangeFlySpeed(-10);
        Assert.Equal(1, viewport.FlySpeed, 0.0001f);

        viewport.ChangeFlySpeed(-100);
        Assert.Equal(OpenGL3DControl.SlowestFlySpeed, viewport.FlySpeed);
        viewport.ChangeFlySpeed(16);
        Assert.Equal(1, viewport.FlySpeed, 0.0001f);
    }

    [Fact]
    public void The_next_window_flies_as_fast_as_the_last_one() => SingleThreadPump.Run(() =>
    {
        SettingsStore.Current.IsTemporary = true;
        using var temp = new TempDirectory();
        using var library = new GameLibrary(temp.GetPath("index"), temp.GetPath("backups"));
        var before = SettingsStore.Current.FlySpeed;
        SettingsStore.Current.FlySpeed = 1;
        try
        {
            using (var window = new MainWindowViewModel(library))
            {
                Assert.Equal("Speed 1×", window.FlySpeedText);
                var changes = new List<string?>();
                window.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

                window.ViewportControl.ChangeFlySpeed(-2);

                Assert.Equal([nameof(window.FlySpeedText)], changes);
                Assert.Equal(FormattableString.CurrentCulture($"Speed {0.64}×"), window.FlySpeedText);
            }
            using var next = new MainWindowViewModel(library);
            Assert.Equal(0.64f, next.ViewportControl.FlySpeed, 0.0001f);
        }
        finally
        {
            SettingsStore.Current.FlySpeed = before;
        }
        return Task.CompletedTask;
    });

    private static bool Press(OpenGL3DControl viewport, Key key, KeyModifiers modifiers = KeyModifiers.None) =>
        Send(viewport, InputElement.KeyDownEvent, key, modifiers);

    private static bool Send(
        OpenGL3DControl viewport, RoutedEvent route, Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        var args = new KeyEventArgs { RoutedEvent = route, Key = key, KeyModifiers = modifiers };
        viewport.RaiseEvent(args);
        return args.Handled;
    }

    private Vector3 Fly(TimeSpan time, int frames)
    {
        var way = Vector3.Zero;
        for (var frame = 0; frame < frames; frame++)
        {
            _clock.Now += time / frames;
            way += _keys.TakeWay();
        }
        return way;
    }

    private static void AssertWay(Vector3 expected, Vector3 actual) =>
        Assert.True((expected - actual).Length < 0.001f, $"Expected {expected}, but the way was {actual}.");

    private static void AssertPosition(Vector3 expected, Vector3 actual) =>
        Assert.True((expected - actual).Length < 1, $"Expected {expected}, but the camera is at {actual}.");

    private sealed class Clock : TimeProvider
    {
        public TimeSpan Now { get; set; } = TimeSpan.FromHours(1);
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Now.Ticks;
    }
}

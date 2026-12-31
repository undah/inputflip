using InputFlip.Core.Monitors;
using InputFlip.Core.Settings;

namespace InputFlip.Core.Tests;

public sealed class WindowFitTests
{
    // A 1920x1080 screen to the right of the main one, with a taskbar.
    private static readonly ScreenRect Work = new(2560, 304, 4480, 1336);

    private static ScreenRect At(int x, int y, int width, int height) => new(x, y, x + width, y + height);

    [Fact]
    public void Follows_the_content_until_a_height_is_chosen()
    {
        Assert.Equal(599, WindowFit.Height(null, 599, 160, 984));
        Assert.Equal(700, WindowFit.Height(null, 700, 160, 984));
        Assert.Equal(450, WindowFit.Height(450, 700, 160, 984));
    }

    [Fact]
    public void Never_taller_than_the_screen_or_smaller_than_the_minimum()
    {
        Assert.Equal(984, WindowFit.Height(null, 2400, 160, 984));
        Assert.Equal(984, WindowFit.Height(1300, 500, 160, 984));
        Assert.Equal(160, WindowFit.Height(null, 90, 160, 984));
        Assert.Equal(160, WindowFit.Height(null, 500, 160, 100)); // a screen smaller than the minimum
        Assert.Equal(380, WindowFit.Width(null, 380, 1872));
        Assert.Equal(1872, WindowFit.Width(5000, 380, 1872));
        Assert.Equal(380, WindowFit.Width(100, 380, 1872));
    }

    [Fact]
    public void Dragging_an_edge_back_to_the_content_makes_it_automatic_again()
    {
        Assert.Null(WindowFit.ChosenHeight(610, 599));
        Assert.Null(WindowFit.ChosenHeight(585, 599));
        Assert.Equal(640, WindowFit.ChosenHeight(640, 599));
        Assert.Equal(400, WindowFit.ChosenHeight(400, 599));
        Assert.Null(WindowFit.ChosenWidth(390, 380));
        Assert.Equal(520, WindowFit.ChosenWidth(520, 380));
    }

    [Fact]
    public void Grows_down_while_there_is_room()
    {
        Assert.Equal((2700, 310), WindowFit.Place(At(2700, 310, 396, 606), 396, 760, Work));
    }

    [Fact]
    public void Grows_up_when_there_is_no_room_below_and_goes_back_after()
    {
        var home = At(2700, 700, 396, 606);
        Assert.Equal((2700, 576), WindowFit.Place(home, 396, 760, Work)); // its bottom at 1336
        Assert.Equal((2700, 700), WindowFit.Place(home, 396, 606, Work));
        Assert.Equal((2700, 700), WindowFit.Place(home, 396, 500, Work));
    }

    [Fact]
    public void Grows_to_the_left_at_the_right_edge()
    {
        Assert.Equal((3960, 310), WindowFit.Place(At(4084, 310, 396, 606), 520, 606, Work));
    }

    [Fact]
    public void A_window_left_partly_off_the_screen_only_moves_by_what_it_grew()
    {
        var home = At(2700, 1000, 396, 606); // 270 px below the screen
        Assert.Equal((2700, 1000), WindowFit.Place(home, 396, 606, Work));
        Assert.Equal((2700, 900), WindowFit.Place(home, 396, 706, Work));
    }

    [Fact]
    public void An_open_brightness_panel_brings_the_whole_window_onto_the_screen()
    {
        var home = At(2700, 1000, 396, 606);
        Assert.Equal((2700, 612), WindowFit.Place(home, 396, 724, Work, allOfIt: true));
        Assert.Equal((2700, 310), WindowFit.Place(At(2700, 310, 396, 606), 396, 724, Work, allOfIt: true)); // it already fits
    }

    [Fact]
    public void Never_pushes_the_title_bar_off_the_top()
    {
        Assert.Equal((2700, 304), WindowFit.Place(At(2700, 320, 396, 606), 396, 1100, Work));
        // Already above the screen: leave it there.
        Assert.Equal((2700, 290), WindowFit.Place(At(2700, 290, 396, 606), 396, 1100, Work));
    }

    [Fact]
    public void Opens_with_the_whole_window_on_the_screen()
    {
        Assert.Equal((2700, 576), WindowFit.Inside(2700, 1042, 396, 760, Work));
        Assert.Equal((4084, 304), WindowFit.Inside(4400, 100, 396, 760, Work));
        Assert.Equal((2560, 304), WindowFit.Inside(2000, 400, 396, 2000, Work)); // too tall: the top stays reachable
    }

    [Fact]
    public void The_chosen_size_is_saved_and_an_automatic_one_is_left_out()
    {
        string dir = Path.Combine(Path.GetTempPath(), "inputflip-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            Log.FilePath = Path.Combine(dir, "test.log");
            string path = Path.Combine(dir, "settings.json");
            var store = new SettingsStore(path);
            Assert.True(store.Save(new AppSettings { WindowPosition = new WindowPlacement { X = 10, Y = 20 } }));
            Assert.DoesNotContain("height", File.ReadAllText(path));
            Assert.Null(store.Load().Settings.WindowPosition!.Height);

            var sized = new WindowPlacement { X = 10, Y = 20, Width = 520, Height = 700 };
            Assert.True(store.Save(new AppSettings { WindowPosition = sized }));
            Assert.True(sized.Same(store.Load().Settings.WindowPosition));
            Assert.False(sized.Same(new WindowPlacement { X = 10, Y = 20 }));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}

using System.Threading;
using System.Windows;
using Xunit;

namespace DaFangYue.Tests;

public class WindowPresentationTests
{
    [Fact]
    public void Restore_NormalizesHiddenMinimizedWindowBeforeShowingIt()
    {
        Exception? failure = null;
        var restored = false;
        var thread = new Thread(() =>
        {
            try
            {
                var window = new Window { ShowInTaskbar = false, WindowState = WindowState.Minimized };

                WindowPresentation.Restore(window);

                restored = window.IsVisible && window.WindowState == WindowState.Normal;
                window.Close();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "STA verification thread timed out.");

        Assert.Null(failure);
        Assert.True(restored);
    }
}

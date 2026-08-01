using System.Windows;

namespace DaFangYue;

public static class WindowPresentation
{
	public static void Restore(Window window)
	{
		if (window.WindowState == WindowState.Minimized)
			window.WindowState = WindowState.Normal;

		if (!window.IsVisible)
			window.Show();

		window.Activate();
	}
}

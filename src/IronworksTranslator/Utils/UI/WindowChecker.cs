using WpfScreenHelper;

namespace IronworksTranslator.Utils.UI
{
    public static class WindowChecker
    {
        public static bool IsMinimized(double top, double left)
        {
            var virtualLeft = SystemParameters.VirtualScreenLeft;
            var virtualTop = SystemParameters.VirtualScreenTop;
            var virtualWidth = SystemParameters.VirtualScreenWidth;
            var virtualHeight = SystemParameters.VirtualScreenHeight;
            return top < virtualTop - virtualHeight || left < virtualLeft - virtualWidth;
        }

        public static bool IsMaximized(double top, double left)
        {
            var virtualRight = SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth;
            var virtualBottom = SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight;
            return top > virtualBottom || left > virtualRight;
        }

        internal static bool ShouldApplySavedPosition(
            double savedLeft,
            double savedTop,
            double windowWidth,
            double windowHeight,
            Rect screenWorkingArea)
        {
            if (double.IsNaN(savedLeft) || double.IsInfinity(savedLeft) ||
                double.IsNaN(savedTop) || double.IsInfinity(savedTop))
            {
                return false;
            }

            var effectiveWidth = double.IsNaN(windowWidth) || windowWidth <= 0 ? 100 : windowWidth;
            var effectiveHeight = double.IsNaN(windowHeight) || windowHeight <= 0 ? 100 : windowHeight;
            var windowRect = new Rect(savedLeft, savedTop, effectiveWidth, effectiveHeight);
            var intersection = Rect.Intersect(screenWorkingArea, windowRect);
            return !intersection.IsEmpty && intersection.Width > 0 && intersection.Height > 0;
        }

        public static void RestoreWindowPosition(
            Window window,
            double savedTop,
            double savedLeft,
            string? savedDeviceName)
        {
            var matchedScreen = Screen.AllScreens
                .FirstOrDefault(screen => string.Equals(screen.DeviceName, savedDeviceName, StringComparison.OrdinalIgnoreCase));

            if (matchedScreen != null &&
                ShouldApplySavedPosition(savedLeft, savedTop, window.ActualWidth > 0 ? window.ActualWidth : window.Width, window.ActualHeight > 0 ? window.ActualHeight : window.Height, matchedScreen.WpfWorkingArea))
            {
                window.Left = savedLeft;
                window.Top = savedTop;
                return;
            }

            var fallbackScreen = matchedScreen ?? Screen.PrimaryScreen;
            if (fallbackScreen != null)
            {
                WindowHelper.SetWindowPosition(window, WpfScreenHelper.Enum.WindowPositions.Center, fallbackScreen);
            }
        }
    }
}

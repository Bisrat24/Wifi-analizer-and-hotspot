using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace WifiAnalyzerHotspot.Converters
{
    internal static class FrozenBrushes
    {
        public static readonly SolidColorBrush DefaultTabFallback = Freeze(Color.FromRgb(0x1F, 0x24, 0x33));
        public static readonly SolidColorBrush ActiveTabBg = Freeze(Color.FromArgb(50, 0, 229, 255));
        public static readonly SolidColorBrush InactiveTabBg = Freeze(Color.FromRgb(0x14, 0x17, 0x22));
        public static readonly SolidColorBrush Cyan = Freeze(Color.FromRgb(0x00, 0xE5, 0xFF));
        public static readonly SolidColorBrush Green = Freeze(Color.FromRgb(0x00, 0xE6, 0x76));
        public static readonly SolidColorBrush Yellow = Freeze(Color.FromRgb(0xFF, 0xEA, 0x00));
        public static readonly SolidColorBrush Red = Freeze(Color.FromRgb(0xFF, 0x52, 0x52));
        public static readonly SolidColorBrush BandInactiveBg = Freeze(Color.FromRgb(0x1E, 0x23, 0x33));
        public static readonly SolidColorBrush DarkText = Freeze(Color.FromRgb(0x0C, 0x0E, 0x14));

        private static SolidColorBrush Freeze(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }
    }

    public class TabVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value == null || parameter == null) return Visibility.Collapsed;
            return value.ToString()!.Equals(parameter.ToString(), StringComparison.OrdinalIgnoreCase)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class TabActiveBrushConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value == null || parameter == null) return FrozenBrushes.DefaultTabFallback;
            bool isActive = value.ToString()!.Equals(parameter.ToString(), StringComparison.OrdinalIgnoreCase);
            return isActive ? FrozenBrushes.ActiveTabBg : FrozenBrushes.InactiveTabBg;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class TabActiveBorderBrushConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value == null || parameter == null) return Brushes.Transparent;
            bool isActive = value.ToString()!.Equals(parameter.ToString(), StringComparison.OrdinalIgnoreCase);
            return isActive ? FrozenBrushes.Cyan : Brushes.Transparent;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class SignalToBrushConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is int signal)
            {
                if (signal >= 75) return FrozenBrushes.Green;
                if (signal >= 50) return FrozenBrushes.Cyan;
                if (signal >= 30) return FrozenBrushes.Yellow;
                return FrozenBrushes.Red;
            }
            return Brushes.Gray;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class BandActiveBrushConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value == null || parameter == null) return FrozenBrushes.BandInactiveBg;
            bool isSelected = value.ToString()!.Equals(parameter.ToString(), StringComparison.OrdinalIgnoreCase);
            return isSelected ? FrozenBrushes.Cyan : FrozenBrushes.BandInactiveBg;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class BandActiveForegroundConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value == null || parameter == null) return Brushes.White;
            bool isSelected = value.ToString()!.Equals(parameter.ToString(), StringComparison.OrdinalIgnoreCase);
            return isSelected ? FrozenBrushes.DarkText : Brushes.White;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class HotspotStateToBrushConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is Models.HotspotState state)
            {
                return state switch
                {
                    Models.HotspotState.On => FrozenBrushes.Green,
                    Models.HotspotState.InTransition => FrozenBrushes.Yellow,
                    _ => FrozenBrushes.Red
                };
            }
            return Brushes.Gray;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class BoolToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool b = value is bool flag && flag;
            if (parameter?.ToString() == "Inverse") b = !b;
            return b ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class InverseBooleanConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is bool b) return !b;
            return true;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is bool b) return !b;
            return false;
        }
    }
}

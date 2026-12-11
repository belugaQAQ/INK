using MaterialColor;
using Microsoft.Win32;
using iNKORE.UI.WPF.Modern;
using System;
using System.Windows;
using System.Windows.Media;
using Application = System.Windows.Application;
using System.Windows.Controls;
using System.Linq;

namespace Ink_Canvas
{
    public partial class MainWindow : Window
    {
        public string GetMainWindowTheme()
        {
            if (currentMode != 0)
            {
                return Settings.Canvas.UsingWhiteboard ? "Light" : "Dark";
            }
            else
            {
                return (ThemeManager.GetRequestedTheme(window).ToString() == "Light") ? "Light" : "Dark";
            }
        }

        void RemoveResourceDictionary(Uri uri)
        {
            var dictionaries = Application.Current.Resources.MergedDictionaries;
            var dictionaryToRemove = dictionaries.FirstOrDefault(d => d.Source == uri);

            if (dictionaryToRemove != null)
            {
                dictionaries.Remove(dictionaryToRemove);
            }
        }

        private void ComboBoxTheme_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!isLoaded) return;
            Settings.Appearance.Theme = ComboBoxTheme.SelectedIndex;
            SystemEvents_UserPreferenceChanged(null, null);
            SaveSettingsToFile();
        }

        private static readonly DynamicScheme _m3eLightScheme =
            new DynamicScheme(DynamicScheme.DefaultBlueSeed, isDark: false, ThemeVariant.TonalSpot);
        private static readonly DynamicScheme _m3eDarkScheme =
            new DynamicScheme(DynamicScheme.DefaultBlueSeed, isDark: true, ThemeVariant.TonalSpot);

        private ResourceDictionary _m3eThemeDict;
        private ResourceDictionary _m3eBoardThemeDict;

        private static Color ToMediaColor(uint argb, byte? overrideAlpha = null)
        {
            byte a = overrideAlpha ?? (byte)((argb >> 24) & 0xFF);
            byte r = (byte)((argb >> 16) & 0xFF);
            byte g = (byte)((argb >> 8) & 0xFF);
            byte b = (byte)(argb & 0xFF);
            return Color.FromArgb(a, r, g, b);
        }

        private static SolidColorBrush ToBrush(uint argb, double opacity = 1.0)
        {
            var brush = new SolidColorBrush(ToMediaColor(argb)) { Opacity = opacity };
            if (brush.CanFreeze) brush.Freeze();
            return brush;
        }

        private void ApplyM3EBoardTheme(bool isLight)
        {
            var scheme = isLight ? _m3eLightScheme : _m3eDarkScheme;
            var dict = new ResourceDictionary
            {
                ["BoardTheme"] = isLight ? ElementTheme.Light : ElementTheme.Dark,
                ["BoardBarBackground"] = ToBrush(scheme.SurfaceContainer, 0.92),
                ["BoardBarTitleBackground"] = ToBrush(scheme.PrimaryContainer, 0.85),
                ["BoardBarSelectedBackground"] = ToBrush(scheme.PrimaryContainer, 0.75),
                ["BoardBarBorderBrush"] = ToBrush(scheme.OutlineVariant, 0.85),
                ["BoardBarForeground"] = ToBrush(scheme.OnSurface),
                ["BoardBarForegroundColor"] = ToMediaColor(scheme.OnSurfaceVariant),
                ["BoardBarButtonBackgroundKey"] = Colors.Transparent,
                ["BoardBarButtonBackgroundPointerOverKey"] = ToMediaColor(scheme.Primary, 0x22),
                ["BoardBarButtonButtonBackgroundPressedKey"] = ToMediaColor(scheme.Primary, 0x44),
            };

            var dictionaries = Application.Current.Resources.MergedDictionaries;
            dictionaries.Add(dict);
            if (_m3eBoardThemeDict != null) dictionaries.Remove(_m3eBoardThemeDict);
            _m3eBoardThemeDict = dict;
        }

        private void ApplyM3EAppTheme(bool isLight)
        {
            var scheme = isLight ? _m3eLightScheme : _m3eDarkScheme;
            var primaryBrush = ToBrush(scheme.Primary);
            var onPrimaryBrush = ToBrush(scheme.OnPrimary);
            var primaryContainerBrush = ToBrush(scheme.PrimaryContainer);
            var onPrimaryContainerBrush = ToBrush(scheme.OnPrimaryContainer);
            var secondaryBrush = ToBrush(scheme.Secondary);
            var secondaryContainerBrush = ToBrush(scheme.SecondaryContainer);
            var tertiaryBrush = ToBrush(scheme.Tertiary);
            var surfaceBrush = ToBrush(scheme.Surface);
            var surfaceVariantBrush = ToBrush(scheme.SurfaceVariant);
            var surfaceContainerLowestBrush = ToBrush(scheme.SurfaceContainerLowest);
            var surfaceContainerLowBrush = ToBrush(scheme.SurfaceContainerLow);
            var surfaceContainerBrush = ToBrush(scheme.SurfaceContainer);
            var surfaceContainerHighBrush = ToBrush(scheme.SurfaceContainerHigh);
            var surfaceContainerHighestBrush = ToBrush(scheme.SurfaceContainerHighest);
            var onSurfaceBrush = ToBrush(scheme.OnSurface);
            var onSurfaceVariantBrush = ToBrush(scheme.OnSurfaceVariant);
            var outlineBrush = ToBrush(scheme.Outline);
            var outlineVariantBrush = ToBrush(scheme.OutlineVariant);
            var errorBrush = ToBrush(scheme.Error);
            var onErrorBrush = ToBrush(scheme.OnError);

            var dict = new ResourceDictionary
            {
                // Full M3E semantic tokens
                ["M3EPrimaryBrush"] = primaryBrush,
                ["M3EOnPrimaryBrush"] = onPrimaryBrush,
                ["M3EPrimaryContainerBrush"] = primaryContainerBrush,
                ["M3EOnPrimaryContainerBrush"] = onPrimaryContainerBrush,
                ["M3ESecondaryBrush"] = secondaryBrush,
                ["M3ESecondaryContainerBrush"] = secondaryContainerBrush,
                ["M3ETertiaryBrush"] = tertiaryBrush,
                ["M3ESurfaceBrush"] = surfaceBrush,
                ["M3ESurfaceVariantBrush"] = surfaceVariantBrush,
                ["M3ESurfaceContainerLowestBrush"] = surfaceContainerLowestBrush,
                ["M3ESurfaceContainerLowBrush"] = surfaceContainerLowBrush,
                ["M3ESurfaceContainerBrush"] = surfaceContainerBrush,
                ["M3ESurfaceContainerHighBrush"] = surfaceContainerHighBrush,
                ["M3ESurfaceContainerHighestBrush"] = surfaceContainerHighestBrush,
                ["M3EOnSurfaceBrush"] = onSurfaceBrush,
                ["M3EOnSurfaceVariantBrush"] = onSurfaceVariantBrush,
                ["M3EOutlineBrush"] = outlineBrush,
                ["M3EOutlineVariantBrush"] = outlineVariantBrush,
                ["M3EErrorBrush"] = errorBrush,
                ["M3EOnErrorBrush"] = onErrorBrush,

                // ICA Floating Bar & Settings tokens
                ["FloatBarBackground"] = ToBrush(scheme.SurfaceContainer, 0.92),
                ["FloatBarBackgroundWithoutOpacity"] = ToBrush(scheme.SurfaceContainer, 0.98),
                ["FloatBarTitleBackground"] = ToBrush(scheme.PrimaryContainer, 0.85),
                ["FloatBarSelectedBackground"] = ToBrush(scheme.PrimaryContainer, 0.75),
                ["FloatBarBorderBrush"] = ToBrush(scheme.OutlineVariant, 0.85),
                ["FloatBarForeground"] = onSurfaceBrush,
                ["FloatBarForegroundColor"] = ToMediaColor(scheme.OnSurfaceVariant),

                ["SettingsPageForeground"] = onSurfaceBrush,
                ["SettingsPageAnnotationForeground"] = onSurfaceVariantBrush,
                ["SettingsPageBorderBrush"] = ToBrush(scheme.OutlineVariant, 0.85),
                ["SettingsPageBackground"] = ToBrush(scheme.Surface, 0.96),

                ["RedBrush"] = errorBrush,
                ["PurpleBrush"] = tertiaryBrush,

                ["FloatBarButtonBackgroundKey"] = Colors.Transparent,
                ["FloatBarButtonBackgroundPointerOverKey"] = ToMediaColor(scheme.Primary, 0x22),
                ["FloatBarButtonButtonBackgroundPressedKey"] = ToMediaColor(scheme.Primary, 0x44),

                // ICA PopupWindow tokens
                ["PopupWindowBackground"] = ToBrush(scheme.SurfaceContainerHigh, 0.96),
                ["PopupWindowBorderBrush"] = ToBrush(scheme.Primary, 0.85),
                ["PopupWindowForeground"] = onSurfaceBrush,
                ["PopupWindowDarkBlueBorderBackground"] = ToBrush(scheme.Primary, 0.92),
                ["PopupWindowDarkBlueBorderBrush"] = ToBrush(scheme.Primary, 0.85),
                ["PopupWindowDarkBlueBorderForeground"] = ToBrush(scheme.OnPrimary, 0.95),

                // iNKORE.UI.WPF.Modern control theme overrides
                ["SystemControlHighlightAccentBrush"] = primaryBrush,
                ["SystemControlForegroundAccentBrush"] = primaryBrush,
                ["ToggleSwitchFillOn"] = primaryBrush,
                ["ToggleSwitchFillOnPointerOver"] = primaryBrush,
                ["ToggleSwitchFillOnPressed"] = primaryContainerBrush,
                ["ToggleSwitchKnobFillOn"] = onPrimaryBrush,
                ["ToggleSwitchKnobFillOnPointerOver"] = onPrimaryBrush,
                ["ToggleSwitchKnobFillOnPressed"] = onPrimaryContainerBrush,
                ["SliderTrackValueFill"] = primaryBrush,
                ["SliderTrackValueFillPointerOver"] = primaryBrush,
                ["SliderTrackValueFillPressed"] = primaryBrush,
                ["SliderThumbBackground"] = primaryBrush,
                ["SliderThumbBackgroundPointerOver"] = primaryBrush,
                ["SliderThumbBackgroundPressed"] = primaryContainerBrush,
                ["SliderTrackFill"] = surfaceContainerHighestBrush,
                ["SliderTrackFillPointerOver"] = surfaceContainerHighestBrush,
                ["SliderTrackFillPressed"] = surfaceContainerHighestBrush,
                ["ButtonBackground"] = surfaceContainerHighBrush,
                ["ButtonBackgroundPointerOver"] = ToBrush(scheme.PrimaryContainer, 0.75),
                ["ButtonBackgroundPressed"] = ToBrush(scheme.PrimaryContainer, 0.95),
                ["ButtonBorderBrush"] = outlineVariantBrush,
                ["ComboBoxBackground"] = surfaceContainerLowBrush,
                ["ComboBoxBorderBrush"] = outlineVariantBrush,
                ["TextControlBackground"] = surfaceContainerLowBrush,
                ["TextControlBorderBrush"] = outlineVariantBrush,
            };

            var dictionaries = Application.Current.Resources.MergedDictionaries;
            dictionaries.Add(dict);
            if (_m3eThemeDict != null) dictionaries.Remove(_m3eThemeDict);
            _m3eThemeDict = dict;

            ThemeManager.Current.AccentColor = ToMediaColor(scheme.Primary);
        }

        private void SetBoardTheme()
        {
            var lightBoardUri = new Uri("Resources/Styles/Light-Board.xaml", UriKind.Relative);
            var darkBoardUri = new Uri("Resources/Styles/Dark-Board.xaml", UriKind.Relative);
            if (Settings.Canvas.UsingWhiteboard)
            {
                ResourceDictionary rd = new ResourceDictionary { Source = lightBoardUri };
                Application.Current.Resources.MergedDictionaries.Add(rd);
                RemoveResourceDictionary(darkBoardUri);
                ApplyM3EBoardTheme(true);
            }
            else
            {
                ResourceDictionary rd = new ResourceDictionary { Source = darkBoardUri };
                Application.Current.Resources.MergedDictionaries.Add(rd);
                RemoveResourceDictionary(lightBoardUri);
                ApplyM3EBoardTheme(false);
            }
        }

        private void SetTheme(string theme)
        {
            var lightUri = new Uri("Resources/Styles/Light.xaml", UriKind.Relative);
            var darkUri = new Uri("Resources/Styles/Dark.xaml", UriKind.Relative);

            SetBoardTheme();

            if (theme == "Light")
            {
                ResourceDictionary rd = new ResourceDictionary { Source = lightUri };
                Application.Current.Resources.MergedDictionaries.Add(rd);
                RemoveResourceDictionary(darkUri);
                ThemeManager.SetRequestedTheme(window, ElementTheme.Light);
                ThemeManager.Current.ApplicationTheme = ApplicationTheme.Light;
                ApplyM3EAppTheme(true);
            }
            else if (theme == "Dark")
            {
                ResourceDictionary rd = new ResourceDictionary { Source = darkUri };
                Application.Current.Resources.MergedDictionaries.Add(rd);
                RemoveResourceDictionary(lightUri);
                ThemeManager.SetRequestedTheme(window, ElementTheme.Dark);
                ThemeManager.Current.ApplicationTheme = ApplicationTheme.Dark;
                ApplyM3EAppTheme(false);
            }

            if (!Settings.Appearance.IsColorfulViewboxFloatingBar) // 还原浮动工具栏背景色
            {
                EnableTwoFingerGestureBorder.Background = BorderDrawShape.Background;
                BorderFloatingBarMainControls.Background = BorderDrawShape.Background;
                BorderFloatingBarMoveControls.Background = BorderDrawShape.Background;
                BtnPPTSlideShowEnd.Background = BorderDrawShape.Background;
            }
        }

        private void SystemEvents_UserPreferenceChanged(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
        {
            switch (Settings.Appearance.Theme)
            {
                case 0:
                    SetTheme("Light");
                    break;
                case 1:
                    SetTheme("Dark");
                    break;
                case 2:
                    if (IsSystemThemeLight()) SetTheme("Light");
                    else SetTheme("Dark");
                    break;
            }
        }

        private bool IsSystemThemeLight()
        {
            bool light = false;
            try
            {
                RegistryKey registryKey = Registry.CurrentUser;
                RegistryKey themeKey = registryKey.OpenSubKey("software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize");
                int keyValue = 0;
                if (themeKey != null)
                {
                    keyValue = (int)themeKey.GetValue("SystemUsesLightTheme");
                }
                if (keyValue == 1) light = true;
            }
            catch { }
            return light;
        }
    }
}
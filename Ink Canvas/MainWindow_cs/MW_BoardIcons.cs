using Ink_Canvas.Helpers;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Media;
using Application = System.Windows.Application;
using System.Diagnostics;

namespace Ink_Canvas
{
    public partial class MainWindow : Window
    {
        private void BoardChangeBackgroundColorBtn_Click(object sender, RoutedEventArgs e)
        {
            if (!isLoaded) return;
            Settings.Canvas.UsingWhiteboard = !Settings.Canvas.UsingWhiteboard;
            SaveSettingsToFile();
            if (Settings.Canvas.UsingWhiteboard)
            {
                if (inkColor == 5) lastBoardInkColor = 0;
            }
            else
            {
                if (inkColor == 0) lastBoardInkColor = 5;
            }
            ComboBoxTheme_SelectionChanged(null, null);
            CheckColorTheme(true);
            BoardPen.SetResourceReference(Border.BackgroundProperty, BoardPen.Opacity == 1 ? "BoardBarBackground" : "BoardBarSelectedBackground");
            BoardEraser.SetResourceReference(Border.BackgroundProperty, BoardEraser.Opacity == 1 ? "BoardBarBackground" : "BoardBarSelectedBackground");
            BoardSelect.SetResourceReference(Border.BackgroundProperty, BoardSelect.Opacity == 1 ? "BoardBarBackground" : "BoardBarSelectedBackground");
            BoardEraserByStrokes.SetResourceReference(Border.BackgroundProperty, BoardEraserByStrokes.Opacity == 1 ? "BoardBarBackground" : "BoardBarSelectedBackground");
        }

        private void BoardEraserIcon_Click(object sender, RoutedEventArgs e)
        {
            if (BoardEraser.Opacity != 1)
            {
                AnimationsHelper.ShowWithSlideFromBottomAndFade(BoardDeleteIcon);
            }
            else
            {
                forceEraser = true;
                forcePointEraser = true;
                double k = 1;
                switch (Settings.Canvas.EraserSize)
                {
                    case 0:
                        k = 0.5;
                        break;
                    case 1:
                        k = 0.8;
                        break;
                    case 3:
                        k = 1.25;
                        break;
                    case 4:
                        k = 1.8;
                        break;
                }
                UpdateEraserSizeFromSettings();
                inkCanvas.EditingMode = InkCanvasEditingMode.None;
                EnableEraserOverlay(hitTestVisible: true);
                drawingShapeMode = 0;

                inkCanvas_EditingModeChanged(inkCanvas, null);
                CancelSingleFingerDragMode();

                HideSubPanels("eraser");
            }
        }

        private void BoardEraserIconByStrokes_Click(object sender, RoutedEventArgs e)
        {
            if (BoardEraserByStrokes.Opacity != 1)
            {
                AnimationsHelper.ShowWithSlideFromBottomAndFade(BoardDeleteIcon);
            }
            else
            {
                forceEraser = true;
                forcePointEraser = false;

                DisableEraserOverlay();
                inkCanvas.EraserShape = new EllipseStylusShape(5, 5);
                inkCanvas.EditingMode = InkCanvasEditingMode.EraseByStroke;
                drawingShapeMode = 0;

                inkCanvas_EditingModeChanged(inkCanvas, null);
                CancelSingleFingerDragMode();

                HideSubPanels("eraserByStrokes");
            }
        }

        private void BoardSymbolIconDelete_Click(object sender, RoutedEventArgs e)
        {
            PenIcon_Click(null, null);
            SymbolIconDelete_MouseUp(sender, e);
        }

        private void BoardLaunchEasiCamera_Click(object sender, RoutedEventArgs e)
        {
            ImageBlackboard_Click(null, null);
            SoftwareLauncher.LaunchEasiCamera("希沃视频展台");
        }

        private void BoardLaunchDesmos_Click(object sender, RoutedEventArgs e)
        {
            HideSubPanelsImmediately();
            ImageBlackboard_Click(null, null);
            Process.Start("https://www.desmos.com/calculator?lang=zh-CN");
        }

    }
}
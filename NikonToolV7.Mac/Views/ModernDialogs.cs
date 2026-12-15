using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using AIPhotoManagerPro.Models;
using AIPhotoManagerPro.Services;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace AIPhotoManagerPro.Views
{
    public static class UiTheme
    {
        public static SolidColorBrush Brush(string hex) => new SolidColorBrush(Color.Parse(hex));

        public static readonly SolidColorBrush BgMain = Brush("#1E1E1E");
        public static readonly SolidColorBrush BgSidebar = Brush("#252526");
        public static readonly SolidColorBrush BgCard = Brush("#2D2D30");
        public static readonly SolidColorBrush BgInput = Brush("#161618");
        public static readonly SolidColorBrush Border = Brush("#3E3E42");
        public static readonly SolidColorBrush Gold = Brush("#D99B16");
        public static readonly SolidColorBrush GoldLight = Brush("#F4C150");
        public static readonly SolidColorBrush Blue = Brush("#0078D4");
        public static readonly SolidColorBrush Success = Brush("#2EA043");
        public static readonly SolidColorBrush Danger = Brush("#D13438");
        public static readonly SolidColorBrush TextMain = Brush("#E8E8E8");
        public static readonly SolidColorBrush TextMuted = Brush("#9D9D9D");

        private static WindowIcon? _cachedAppIcon;

        public static void SetWindowIcon(Window win)
        {
            try
            {
                if (_cachedAppIcon == null)
                {
                    // Prefer crisp 256x256 circular transparent logo (matches Windows V7 Taskbar & macOS Dock)
                    string circlePng = LicenseService.GetLogoPath("logo_circle.png");
                    if (File.Exists(circlePng))
                    {
                        _cachedAppIcon = new WindowIcon(circlePng);
                    }
                    else
                    {
                        string icoPath = LicenseService.GetLogoPath("logo1.ico");
                        if (File.Exists(icoPath))
                        {
                            _cachedAppIcon = new WindowIcon(icoPath);
                        }
                        else
                        {
                            string logo = LicenseService.GetLogoPath("logo1.png");
                            if (File.Exists(logo))
                                _cachedAppIcon = new WindowIcon(logo);
                        }
                    }
                }

                if (_cachedAppIcon != null)
                    win.Icon = _cachedAppIcon;
            }
            catch { }
        }
    }

    public static class StoragePickerHelper
    {
        public static async Task<string?> PickFolderAsync(Window owner, string title = "Chọn thư mục ảnh")
        {
            try
            {
                var top = TopLevel.GetTopLevel(owner);
                if (top?.StorageProvider == null) return null;

                var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
                {
                    Title = title,
                    AllowMultiple = false
                });
                var first = folders.FirstOrDefault();
                return first?.TryGetLocalPath();
            }
            catch
            {
                return null;
            }
        }

        public static async Task<string?> PickImageFileAsync(Window owner, string title = "Chọn tệp ảnh")
        {
            try
            {
                var top = TopLevel.GetTopLevel(owner);
                if (top?.StorageProvider == null) return null;

                var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = title,
                    AllowMultiple = false,
                    FileTypeFilter = new[]
                    {
                        new FilePickerFileType("Tệp hình ảnh")
                        {
                            Patterns = new[] { "*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp", "*.tif", "*.tiff" }
                        },
                        FilePickerFileTypes.All
                    }
                });
                return files.FirstOrDefault()?.TryGetLocalPath();
            }
            catch
            {
                return null;
            }
        }

        public static async Task<string?> SaveTextFileAsync(Window owner, string title, string defaultFileName)
        {
            try
            {
                var top = TopLevel.GetTopLevel(owner);
                if (top?.StorageProvider == null) return null;

                var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = title,
                    SuggestedFileName = defaultFileName,
                    DefaultExtension = "txt"
                });
                return file?.TryGetLocalPath();
            }
            catch
            {
                return null;
            }
        }
    }

    public class SplashWindow : Window
    {
        public SplashWindow()
        {
            Title = "Nikon Studio Tool V7 — macOS Edition";
            Width = 430;
            Height = 240;
            CanResize = false;
            SystemDecorations = SystemDecorations.BorderOnly;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = UiTheme.Brush("#1C1C1E");
            UiTheme.SetWindowIcon(this);

            var stack = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Spacing = 10,
                Margin = new Thickness(24)
            };

            var logoBmp = AvaloniaImageHelper.LoadBitmapFromFile(LicenseService.GetLogoPath("logo_circle.png"), 64)
                          ?? AvaloniaImageHelper.LoadBitmapFromFile(LicenseService.GetLogoPath("logo1.png"), 64);
            if (logoBmp != null)
            {
                stack.Children.Add(new Image
                {
                    Source = logoBmp,
                    Width = 58,
                    Height = 58,
                    HorizontalAlignment = HorizontalAlignment.Center
                });
            }

            stack.Children.Add(new TextBlock
            {
                Text = "NIKON STUDIO TOOL V7",
                FontSize = 18,
                FontWeight = FontWeight.Bold,
                Foreground = UiTheme.GoldLight,
                HorizontalAlignment = HorizontalAlignment.Center
            });

            var macBadge = new Border
            {
                Background = UiTheme.Brush("#1B2A40"),
                BorderBrush = UiTheme.Brush("#2D4A73"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10, 3),
                HorizontalAlignment = HorizontalAlignment.Center,
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Children =
                    {
                        new PathIcon
                        {
                            Data = Geometry.Parse("M18.71,19.5 C17.88,20.74 17,21.95 15.66,21.97 C14.32,22 13.89,21.18 12.37,21.18 C10.84,21.18 10.37,21.95 9.1,22 C7.79,22.05 6.8,20.68 5.96,19.47 C4.25,17 2.94,12.45 4.7,9.39 C5.57,7.87 7.13,6.91 8.82,6.88 C10.1,6.86 11.32,7.75 12.11,7.75 C12.89,7.75 14.37,6.68 15.92,6.84 C16.57,6.87 18.39,7.1 19.56,8.82 C19.47,8.88 17.39,10.1 17.41,12.63 C17.44,15.65 20.06,16.66 20.09,16.67 C20.06,16.74 19.67,18.11 18.71,19.5 Z M13,3.5 C13.73,2.67 14.94,2.04 15.94,2 C16.07,3.17 15.6,4.35 14.9,5.19 C14.21,6.04 13.07,6.7 11.95,6.61 C11.8,5.46 12.36,4.26 13,3.5 Z"),
                            Width = 10,
                            Height = 10,
                            Foreground = UiTheme.Brush("#5AC8FA"),
                            VerticalAlignment = VerticalAlignment.Center
                        },
                        new TextBlock
                        {
                            Text = "macOS Edition  •  Apple Silicon & Intel",
                            FontSize = 10.5,
                            FontWeight = FontWeight.SemiBold,
                            Foreground = UiTheme.Brush("#5AC8FA"),
                            VerticalAlignment = VerticalAlignment.Center
                        }
                    }
                }
            };
            stack.Children.Add(macBadge);

            stack.Children.Add(new TextBlock
            {
                Text = "Đang xác thực bản quyền & khởi tạo môi trường Studio...",
                FontSize = 12,
                Foreground = UiTheme.TextMuted,
                HorizontalAlignment = HorizontalAlignment.Center
            });

            stack.Children.Add(new ProgressBar
            {
                IsIndeterminate = true,
                Width = 280,
                Height = 5,
                Foreground = UiTheme.Gold
            });

            Content = new Border
            {
                BorderBrush = UiTheme.Gold,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Child = stack
            };
        }
    }

    public class WelcomeWindow : Window
    {
        public WelcomeWindow()
        {
            Title = "Chào mừng đến với Nikon Studio Tool V7 — macOS Edition";
            Width = 650;
            Height = 560;
            CanResize = false;
            ExtendClientAreaToDecorationsHint = true;
            ExtendClientAreaTitleBarHeightHint = 36;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = UiTheme.Brush("#1C1C1E");
            UiTheme.SetWindowIcon(this);

            bool isMac = PlatformHelper.IsMacOS;
            ExtendClientAreaChromeHints = isMac
                ? ExtendClientAreaChromeHints.PreferSystemChrome
                : ExtendClientAreaChromeHints.NoChrome;

            string archLabel = isMac
                ? (RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "Apple Silicon" : "Intel Mac")
                : "macOS Edition";

            // 1. Unified macOS Dark Titlebar
            var trafficLights = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center,
                IsVisible = !isMac
            };
            var btnDotClose = new Button
            {
                Width = 12,
                Height = 12,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(6),
                Background = UiTheme.Brush("#FF5F57"),
                BorderBrush = UiTheme.Brush("#E0443E"),
                BorderThickness = new Thickness(0.5),
                Cursor = new Cursor(StandardCursorType.Hand)
            };
            btnDotClose.Click += (_, _) => Close();
            var btnDotMin = new Button
            {
                Width = 12,
                Height = 12,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(6),
                Background = UiTheme.Brush("#FEBC2E"),
                BorderBrush = UiTheme.Brush("#D89E24"),
                BorderThickness = new Thickness(0.5),
                Cursor = new Cursor(StandardCursorType.Hand)
            };
            btnDotMin.Click += (_, _) => WindowState = WindowState.Minimized;
            var dotZoom = new Border
            {
                Width = 12,
                Height = 12,
                CornerRadius = new CornerRadius(6),
                Background = UiTheme.Brush("#3A3A3D"),
                BorderBrush = UiTheme.Brush("#48484D"),
                BorderThickness = new Thickness(0.5)
            };
            trafficLights.Children.Add(btnDotClose);
            trafficLights.Children.Add(btnDotMin);
            trafficLights.Children.Add(dotZoom);

            const string applePath = "M18.71,19.5 C17.88,20.74 17,21.95 15.66,21.97 C14.32,22 13.89,21.18 12.37,21.18 C10.84,21.18 10.37,21.95 9.1,22 C7.79,22.05 6.8,20.68 5.96,19.47 C4.25,17 2.94,12.45 4.7,9.39 C5.57,7.87 7.13,6.91 8.82,6.88 C10.1,6.86 11.32,7.75 12.11,7.75 C12.89,7.75 14.37,6.68 15.92,6.84 C16.57,6.87 18.39,7.1 19.56,8.82 C19.47,8.88 17.39,10.1 17.41,12.63 C17.44,15.65 20.06,16.66 20.09,16.67 C20.06,16.74 19.67,18.11 18.71,19.5 Z M13,3.5 C13.73,2.67 14.94,2.04 15.94,2 C16.07,3.17 15.6,4.35 14.9,5.19 C14.21,6.04 13.07,6.7 11.95,6.61 C11.8,5.46 12.36,4.26 13,3.5 Z";

            var titleCenter = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Spacing = 6,
                IsHitTestVisible = false,
                Children =
                {
                    new PathIcon { Data = Geometry.Parse(applePath), Width = 11, Height = 11, Foreground = UiTheme.Brush("#A1A1A6"), VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = "Nikon Studio Tool V7", FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = UiTheme.Brush("#C8C8CE"), VerticalAlignment = VerticalAlignment.Center }
                }
            };

            var archChip = new Border
            {
                Background = UiTheme.Brush("#2C2C30"),
                BorderBrush = UiTheme.Brush("#3E3E44"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(8, 2),
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
                Child = new TextBlock { Text = archLabel, FontSize = 10, FontWeight = FontWeight.SemiBold, Foreground = UiTheme.Brush("#98989D") }
            };

            var titleGrid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
                Margin = new Thickness(14, 0)
            };
            Grid.SetColumn(trafficLights, 0);
            Grid.SetColumn(titleCenter, 1);
            Grid.SetColumn(archChip, 2);
            titleGrid.Children.Add(trafficLights);
            titleGrid.Children.Add(titleCenter);
            titleGrid.Children.Add(archChip);

            var titleBar = new Border
            {
                Height = 36,
                Background = UiTheme.Brush("#232326"),
                BorderBrush = UiTheme.Brush("#323236"),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = titleGrid
            };
            titleBar.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
                    BeginMoveDrag(e);
            };

            // 2. Centered Apple Pro-App Hero
            var hero = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Spacing = 8,
                Margin = new Thickness(24, 18, 24, 16)
            };

            var logoBmp = AvaloniaImageHelper.LoadBitmapFromFile(LicenseService.GetLogoPath("logo_circle.png"), 128)
                          ?? AvaloniaImageHelper.LoadBitmapFromFile(LicenseService.GetLogoPath("logo1.png"), 128);
            if (logoBmp != null)
            {
                hero.Children.Add(new Border
                {
                    Width = 68,
                    Height = 68,
                    CornerRadius = new CornerRadius(16),
                    Background = UiTheme.Brush("#242428"),
                    BorderBrush = UiTheme.Brush("#3A3A40"),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(5),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Child = new Image { Source = logoBmp, Stretch = Stretch.Uniform }
                });
            }

            hero.Children.Add(new TextBlock
            {
                Text = "Chào mừng đến với Nikon Studio Tool",
                FontSize = 20,
                FontWeight = FontWeight.Bold,
                Foreground = UiTheme.Brush("#F2F2F7"),
                HorizontalAlignment = HorizontalAlignment.Center
            });

            var badgeRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Spacing = 8,
                Children =
                {
                    new Border
                    {
                        Background = UiTheme.Brush("#1B2A40"),
                        BorderBrush = UiTheme.Brush("#2D4A73"),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(10),
                        Padding = new Thickness(10, 3),
                        Child = new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Spacing = 5,
                            Children =
                            {
                                new PathIcon { Data = Geometry.Parse(applePath), Width = 10, Height = 10, Foreground = UiTheme.Brush("#5AC8FA"), VerticalAlignment = VerticalAlignment.Center },
                                new TextBlock { Text = $"macOS Edition • v{LicenseService.GetCurrentAppVersion()}", FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = UiTheme.Brush("#5AC8FA"), VerticalAlignment = VerticalAlignment.Center }
                            }
                        }
                    },
                    new Border
                    {
                        Background = UiTheme.Brush("#28282C"),
                        BorderBrush = UiTheme.Brush("#3A3A40"),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(10),
                        Padding = new Thickness(10, 3),
                        Child = new TextBlock { Text = "Thanh Toan IT • Studio Pro", FontSize = 11, Foreground = UiTheme.Brush("#AEAEB2"), VerticalAlignment = VerticalAlignment.Center }
                    }
                }
            };
            hero.Children.Add(badgeRow);

            // 3. Clean 2-Column Apple "What's New" Feature Grid
            var featureItems = new (string IconPath, string AccentHex, string BgTintHex, string Title, string Desc)[]
            {
                (
                    "M21,19 L21,5 C21,3.9 20.1,3 19,3 L5,3 C3.9,3 3,3.9 3,5 L3,19 C3,20.1 3.9,21 5,21 L19,21 C20.1,21 21,20.1 21,19 Z M8.5,13.5 L11,16.51 L14.5,12 L19,18 L5,18 Z",
                    "#E6B44C", "#2C2416",
                    "Lọc RAW + JPG đồng bộ",
                    "Quản lý NEF, CR3, ARW, RAF, DNG, HEIC & lọc siêu tốc bằng phím C / X."
                ),
                (
                    "M12,12 C14.21,12 16,10.21 16,8 C16,5.79 14.21,4 12,4 C9.79,4 8,5.79 8,8 C8,10.21 9.79,12 12,12 Z M12,14 C9.33,14 4,15.34 4,18 L4,20 L20,20 L20,18 C20,15.34 14.67,14 12,14 Z",
                    "#30D158", "#162A1D",
                    "Lọc Nét & Khuôn mặt AI",
                    "Tự động phát hiện ảnh nhắm mắt, quay mặt, trượt nét và cháy sáng."
                ),
                (
                    "M15.5,14 L14.71,14 L14.43,13.73 C15.41,12.59 16,11.11 16,9.5 C16,5.91 13.09,3 9.5,3 C5.91,3 3,5.91 3,9.5 C3,13.09 5.91,16 9.5,16 C11.11,16 12.59,15.41 13.73,14.43 L14,14.71 L14,15.5 L19,20.49 L20.49,19 Z M9.5,14 C7.01,14 5,11.99 5,9.5 C5,7.01 7.01,5 9.5,5 C11.99,5 14,7.01 14,9.5 C14,11.99 11.99,14 9.5,14 Z",
                    "#0A84FF", "#162436",
                    "Tìm ảnh trùng & Dọn rác",
                    "Quét chính xác dHash / MD5, giữ bản tốt nhất và hoàn tác 1 click."
                ),
                (
                    "M18,8 L17,8 L17,6 C17,3.24 14.76,1 12,1 C9.24,1 7,3.24 7,6 L7,8 L6,8 C4.9,8 4,8.9 4,10 L4,20 C4,21.1 4.9,22 6,22 L18,22 C19.1,22 20,21.1 20,20 L20,10 C20,8.9 19.1,8 18,8 Z M12,17 C10.9,17 10,16.1 10,15 C10,13.9 10.9,13 12,13 C13.1,13 14,13.9 14,15 C14,16.1 13.1,17 12,17 Z M9,8 L9,6 C9,4.34 10.34,3 12,3 C13.66,3 15,4.34 15,6 L15,8 Z",
                    "#5AC8FA", "#162A34",
                    "Đóng dấu Watermark",
                    "Chèn logo, chữ lưới nghiêng & mã tên ảnh hàng loạt bằng SkiaSharp."
                ),
                (
                    "M3.9,12 C3.9,10.29 5.29,8.9 7,8.9 L11,8.9 L11,7 L7,7 C4.24,7 2,9.24 2,12 C2,14.76 4.24,17 7,17 L11,17 L11,15.1 L7,15.1 C5.29,15.1 3.9,13.71 3.9,12 Z M8,13 L16,13 L16,11 L8,11 Z M17,7 L13,7 L13,8.9 L17,8.9 C18.71,8.9 20.1,10.29 20.1,12 C20.1,13.71 18.71,15.1 17,15.1 L13,15.1 L13,17 L17,17 C19.76,17 22,14.76 22,12 C22,9.24 19.76,7 17,7 Z",
                    "#64D2FF", "#182838",
                    "Web chọn ảnh khách hàng",
                    "Tạo album Online hoặc mạng LAN gửi khách chọn & tự gom cặp RAW."
                ),
                (
                    "M13,3 C8.03,3 4,7.03 4,12 L1,12 L4.89,15.89 L4.96,16.03 L9,12 L6,12 C6,8.13 9.13,5 13,5 C16.87,5 20,8.13 20,12 C20,15.87 16.87,19 13,19 C11.07,19 9.32,18.21 8.06,16.94 L6.64,18.36 C8.27,19.99 10.51,21 13,21 C17.97,21 22,16.97 22,12 C22,7.03 17.97,3 13,3 Z M12,8 L12,13 L16.28,15.54 L17,14.33 L13.5,12.25 L13.5,8 Z",
                    "#FF9F0A", "#2D2214",
                    "Cứu ảnh thẻ nhớ an toàn",
                    "Quét khôi phục thẻ SD / CFexpress & Trash theo chế độ Chỉ đọc."
                )
            };

            var featureGrid = new UniformGrid
            {
                Columns = 2,
                Margin = new Thickness(20, 0, 20, 14)
            };

            foreach (var item in featureItems)
            {
                var iconBox = new Border
                {
                    Width = 34,
                    Height = 34,
                    CornerRadius = new CornerRadius(8),
                    Background = UiTheme.Brush(item.BgTintHex),
                    BorderBrush = UiTheme.Brush("#38383E"),
                    BorderThickness = new Thickness(1),
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, 1, 11, 0),
                    Child = new PathIcon
                    {
                        Data = Geometry.Parse(item.IconPath),
                        Width = 16,
                        Height = 16,
                        Foreground = UiTheme.Brush(item.AccentHex),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };

                var textStack = new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = item.Title,
                            FontSize = 12.5,
                            FontWeight = FontWeight.SemiBold,
                            Foreground = UiTheme.Brush("#F2F2F7")
                        },
                        new TextBlock
                        {
                            Text = item.Desc,
                            FontSize = 11.2,
                            Foreground = UiTheme.Brush("#98989D"),
                            TextWrapping = TextWrapping.Wrap,
                            LineHeight = 16
                        }
                    }
                };

                var tileGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
                Grid.SetColumn(iconBox, 0);
                Grid.SetColumn(textStack, 1);
                tileGrid.Children.Add(iconBox);
                tileGrid.Children.Add(textStack);

                featureGrid.Children.Add(new Border
                {
                    Background = UiTheme.Brush("#252529"),
                    BorderBrush = UiTheme.Brush("#34343A"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(12, 10),
                    Margin = new Thickness(5),
                    Child = tileGrid
                });
            }

            // 4. Bottom macOS Sheet Footer
            var shortcutHint = new TextBlock
            {
                Text = "Phím tắt macOS:  ⌘O Mở thư mục  •  ⌘R Làm mới  •  ⌘, Cài đặt",
                FontSize = 11.5,
                Foreground = UiTheme.Brush("#8E8E93"),
                VerticalAlignment = VerticalAlignment.Center
            };

            var btnStart = new Button
            {
                Content = "Tiếp tục",
                MinWidth = 128,
                Padding = new Thickness(22, 8),
                CornerRadius = new CornerRadius(8),
                FontSize = 13,
                FontWeight = FontWeight.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            btnStart.Classes.Add("blue");
            btnStart.Click += (_, _) => Close();

            var footerGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            Grid.SetColumn(shortcutHint, 0);
            Grid.SetColumn(btnStart, 1);
            footerGrid.Children.Add(shortcutHint);
            footerGrid.Children.Add(btnStart);

            var footer = new Border
            {
                Background = UiTheme.Brush("#232326"),
                BorderBrush = UiTheme.Brush("#323236"),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(24, 12),
                Child = footerGrid
            };

            var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto") };
            Grid.SetRow(titleBar, 0);
            Grid.SetRow(hero, 1);
            var bodyScroll = new ScrollViewer { Content = featureGrid };
            Grid.SetRow(bodyScroll, 2);
            Grid.SetRow(footer, 3);
            root.Children.Add(titleBar);
            root.Children.Add(hero);
            root.Children.Add(bodyScroll);
            root.Children.Add(footer);

            Content = new Border
            {
                Background = UiTheme.Brush("#1C1C1E"),
                BorderBrush = UiTheme.Brush("#38383D"),
                BorderThickness = new Thickness(1),
                Child = root
            };

            KeyDown += (_, e) => { if (e.Key == Key.Escape || e.Key == Key.Enter) Close(); };
        }
    }

    public static class ModernDialog
    {
        public static Task ShowInfoAsync(Window? owner, string title, string message)
            => ShowMessageAsync(owner, title, message, "info");

        public static Task ShowErrorAsync(Window? owner, string title, string message)
            => ShowMessageAsync(owner, title, message, "error");

        public static Task ShowWarningAsync(Window? owner, string title, string message)
            => ShowMessageAsync(owner, title, message, "warning");

        public static async Task ShowMessageAsync(Window? owner, string title, string message, string type = "info")
        {
            string accent = type switch
            {
                "error" => "#D13438",
                "warning" => "#D99B16",
                "success" => "#2EA043",
                _ => "#0078D4"
            };
            string icon = type switch
            {
                "error" => "✖",
                "warning" => "⚠",
                "success" => "✔",
                _ => "ℹ"
            };

            var win = new Window
            {
                Title = title,
                Width = 480,
                MinHeight = 190,
                MaxHeight = 520,
                SizeToContent = SizeToContent.Height,
                CanResize = false,
                WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
                Background = UiTheme.BgMain
            };
            UiTheme.SetWindowIcon(win);

            var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };

            var header = new Border
            {
                Background = UiTheme.BgSidebar,
                BorderBrush = UiTheme.Brush(accent),
                BorderThickness = new Thickness(0, 0, 0, 2),
                Padding = new Thickness(18, 12),
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 10,
                    Children =
                    {
                        new TextBlock { Text = icon, FontSize = 18, Foreground = UiTheme.Brush(accent), VerticalAlignment = VerticalAlignment.Center },
                        new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeight.Bold, Foreground = UiTheme.TextMain, VerticalAlignment = VerticalAlignment.Center }
                    }
                }
            };
            Grid.SetRow(header, 0);
            root.Children.Add(header);

            var body = new ScrollViewer
            {
                MaxHeight = 320,
                Margin = new Thickness(18, 16),
                Content = new SelectableTextBlock
                {
                    Text = message,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = UiTheme.TextMain,
                    FontSize = 13.5,
                    LineHeight = 20
                }
            };
            Grid.SetRow(body, 1);
            root.Children.Add(body);

            var btnOk = new Button { Content = "Đóng", MinWidth = 96, HorizontalAlignment = HorizontalAlignment.Right };
            btnOk.Classes.Add(type == "error" ? "danger" : "gold");
            btnOk.Click += (_, _) => win.Close();

            var footer = new Border
            {
                Background = UiTheme.BgSidebar,
                Padding = new Thickness(18, 12),
                Child = btnOk
            };
            Grid.SetRow(footer, 2);
            root.Children.Add(footer);

            win.Content = root;
            await ShowDialogSafeAsync(win, owner);
        }

        public static async Task<bool> AskYesNoAsync(Window? owner, string title, string message, bool isDanger = false)
        {
            bool result = false;
            var win = new Window
            {
                Title = title,
                Width = 490,
                MinHeight = 200,
                MaxHeight = 520,
                SizeToContent = SizeToContent.Height,
                CanResize = false,
                WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
                Background = UiTheme.BgMain
            };
            UiTheme.SetWindowIcon(win);

            string accent = isDanger ? "#D13438" : "#D99B16";
            var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };

            var header = new Border
            {
                Background = UiTheme.BgSidebar,
                BorderBrush = UiTheme.Brush(accent),
                BorderThickness = new Thickness(0, 0, 0, 2),
                Padding = new Thickness(18, 12),
                Child = new TextBlock
                {
                    Text = title,
                    FontSize = 15,
                    FontWeight = FontWeight.Bold,
                    Foreground = UiTheme.TextMain
                }
            };
            Grid.SetRow(header, 0);
            root.Children.Add(header);

            var body = new ScrollViewer
            {
                MaxHeight = 320,
                Margin = new Thickness(18, 16),
                Content = new TextBlock
                {
                    Text = message,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = UiTheme.TextMain,
                    FontSize = 13.5,
                    LineHeight = 20
                }
            };
            Grid.SetRow(body, 1);
            root.Children.Add(body);

            var btnNo = new Button { Content = "Hủy bỏ", MinWidth = 96 };
            btnNo.Classes.Add("studio");
            btnNo.Click += (_, _) => { result = false; win.Close(); };

            var btnYes = new Button { Content = isDanger ? "Xác nhận xóa" : "Đồng ý", MinWidth = 110 };
            btnYes.Classes.Add(isDanger ? "danger" : "gold");
            btnYes.Click += (_, _) => { result = true; win.Close(); };

            var footer = new Border
            {
                Background = UiTheme.BgSidebar,
                Padding = new Thickness(18, 12),
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 10,
                    Children = { btnNo, btnYes }
                }
            };
            Grid.SetRow(footer, 2);
            root.Children.Add(footer);

            win.Content = root;
            await ShowDialogSafeAsync(win, owner);
            return result;
        }

        public static async Task<bool> ShowMaintenanceDialogAsync(Window? owner, MaintenanceStatus status)
        {
            bool recovered = false;
            var win = new Window
            {
                Title = "Thông báo bảo trì hệ thống",
                Width = 410,
                SizeToContent = SizeToContent.Height,
                CanResize = false,
                ExtendClientAreaToDecorationsHint = true,
                ExtendClientAreaChromeHints = ExtendClientAreaChromeHints.NoChrome,
                ExtendClientAreaTitleBarHeightHint = 28,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Background = UiTheme.Brush("#1C1C1E")
            };
            UiTheme.SetWindowIcon(win);

            string monoFont = PlatformHelper.IsMacOS ? "Menlo, Monaco, monospace" : "Consolas, monospace";

            var txtMessage = new TextBlock
            {
                Text = status.Message,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                Foreground = UiTheme.Brush("#EBEBF0"),
                FontSize = 13.5,
                LineHeight = 20
            };

            var lblEndTimeVal = new TextBlock
            {
                Text = status.EndTime ?? "",
                FontFamily = new FontFamily(monoFont),
                FontSize = 12,
                FontWeight = FontWeight.SemiBold,
                Foreground = UiTheme.Brush("#5AC8FA"),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };

            var endTimeSection = new StackPanel
            {
                IsVisible = !string.IsNullOrWhiteSpace(status.EndTime),
                Spacing = 8,
                Margin = new Thickness(0, 10, 0, 0),
                Children =
                {
                    new Border { Height = 1, Background = UiTheme.Brush("#3A3A3F") },
                    new Grid
                    {
                        ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                        Children =
                        {
                            new TextBlock
                            {
                                Text = "Dự kiến hoàn tất",
                                FontSize = 12,
                                Foreground = UiTheme.Brush("#8E8E93"),
                                VerticalAlignment = VerticalAlignment.Center
                            },
                            lblEndTimeVal
                        }
                    }
                }
            };
            Grid.SetColumn(lblEndTimeVal, 1);

            var lblCheckHint = new TextBlock
            {
                Text = "",
                FontSize = 11.5,
                Foreground = UiTheme.Brush("#8E8E93"),
                TextAlignment = TextAlignment.Center,
                IsVisible = false,
                Margin = new Thickness(0, 8, 0, 0)
            };

            // iOS Inset Grouped Card
            var messageCard = new Border
            {
                Background = UiTheme.Brush("#2C2C2E"),
                BorderBrush = UiTheme.Brush("#3A3A3F"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(16, 13),
                Child = new StackPanel
                {
                    Children = { txtMessage, endTimeSection }
                }
            };

            // Top grabber + centered iOS hero
            var grabber = new Border
            {
                Width = 38,
                Height = 4,
                CornerRadius = new CornerRadius(2),
                Background = UiTheme.Brush("#48484D"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 10, 0, 14)
            };

            var iconCircle = new Border
            {
                Width = 56,
                Height = 56,
                CornerRadius = new CornerRadius(28),
                Background = UiTheme.Brush("#2D2212"),
                BorderBrush = UiTheme.Brush("#5E4318"),
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 12),
                Child = new PathIcon
                {
                    Data = Geometry.Parse("M22.7,19 L13.6,9.9 C14.5,7.6 14,4.9 12.1,3 C10.1,1 7.1,0.6 4.7,1.7 L9,6 L6,9 L1.6,4.7 C0.4,7.1 0.9,10.1 2.9,12.1 C4.8,14 7.5,14.5 9.8,13.6 L18.9,22.7 C19.3,23.1 19.9,23.1 20.3,22.7 L22.6,20.4 C23.1,20 23.1,19.3 22.7,19 Z"),
                    Width = 24,
                    Height = 24,
                    Foreground = UiTheme.Brush("#FF9F0A"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };

            var statusPill = new Border
            {
                Background = UiTheme.Brush("#2A2114"),
                BorderBrush = UiTheme.Brush("#4E3919"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10, 3),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 6, 0, 16),
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Children =
                    {
                        new Ellipse { Width = 7, Height = 7, Fill = UiTheme.Brush("#FF9F0A"), VerticalAlignment = VerticalAlignment.Center },
                        new TextBlock { Text = "Đang bảo trì máy chủ", FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = UiTheme.Brush("#FF9F0A"), VerticalAlignment = VerticalAlignment.Center }
                    }
                }
            };

            var contentArea = new StackPanel
            {
                Margin = new Thickness(22, 0, 22, 18),
                Children =
                {
                    grabber,
                    iconCircle,
                    new TextBlock
                    {
                        Text = "Hệ Thống Đang Bảo Trì",
                        FontSize = 18,
                        FontWeight = FontWeight.Bold,
                        Foreground = UiTheme.Brush("#F2F2F7"),
                        TextAlignment = TextAlignment.Center
                    },
                    statusPill,
                    new ScrollViewer
                    {
                        MaxHeight = 200,
                        Content = messageCard
                    },
                    lblCheckHint
                }
            };
            contentArea.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(win).Properties.IsLeftButtonPressed)
                    win.BeginMoveDrag(e);
            };

            // Classic iOS split action buttons at bottom
            var btnExit = new Button
            {
                Content = "Thoát ứng dụng",
                Height = 46,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(0),
                Foreground = UiTheme.Brush("#FF453A"),
                FontSize = 14,
                FontWeight = FontWeight.SemiBold,
                Cursor = new Cursor(StandardCursorType.Hand)
            };
            btnExit.Click += (_, _) => { recovered = false; win.Close(); };

            var btnRetry = new Button
            {
                Content = "Kiểm tra lại",
                Height = 46,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(0),
                Foreground = UiTheme.Brush("#0A84FF"),
                FontSize = 14,
                FontWeight = FontWeight.Bold,
                Cursor = new Cursor(StandardCursorType.Hand)
            };
            btnRetry.Click += async (_, _) =>
            {
                btnRetry.IsEnabled = false;
                btnRetry.Content = "Đang kiểm tra...";
                var fresh = await LicenseService.CheckMaintenanceAsync();
                if (!fresh.IsMaintenance)
                {
                    recovered = true;
                    win.Close();
                    return;
                }
                txtMessage.Text = fresh.Message;
                lblEndTimeVal.Text = fresh.EndTime ?? "";
                endTimeSection.IsVisible = !string.IsNullOrWhiteSpace(fresh.EndTime);
                lblCheckHint.Text = $"Đã kiểm tra lúc {DateTime.Now:HH:mm:ss} — hệ thống vẫn đang bảo trì.";
                lblCheckHint.IsVisible = true;
                btnRetry.Content = "Kiểm tra lại";
                btnRetry.IsEnabled = true;
            };

            var actionGrid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,1,*"),
                Background = UiTheme.Brush("#232326")
            };
            Grid.SetColumn(btnExit, 0);
            var vDivider = new Border { Background = UiTheme.Brush("#38383D") };
            Grid.SetColumn(vDivider, 1);
            Grid.SetColumn(btnRetry, 2);
            actionGrid.Children.Add(btnExit);
            actionGrid.Children.Add(vDivider);
            actionGrid.Children.Add(btnRetry);

            var actionBar = new Border
            {
                BorderBrush = UiTheme.Brush("#38383D"),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Child = actionGrid
            };

            var root = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
            Grid.SetRow(contentArea, 0);
            Grid.SetRow(actionBar, 1);
            root.Children.Add(contentArea);
            root.Children.Add(actionBar);

            win.Content = new Border
            {
                Background = UiTheme.Brush("#1C1C1E"),
                BorderBrush = UiTheme.Brush("#3A3A40"),
                BorderThickness = new Thickness(1),
                Child = root
            };
            await ShowDialogSafeAsync(win, owner);
            return recovered;
        }

        public static async Task ShowServerNotificationAsync(Window? owner, ServerNotification notif)
        {
            var win = new Window
            {
                Title = notif.Title,
                Width = 540,
                MaxHeight = 620,
                SizeToContent = SizeToContent.Height,
                CanResize = false,
                WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
                Background = UiTheme.BgMain
            };
            UiTheme.SetWindowIcon(win);

            var bodyPanel = new StackPanel { Spacing = 12, Margin = new Thickness(20, 16) };

            if (!string.IsNullOrWhiteSpace(notif.ImageUrl))
            {
                var imgControl = new Image { MaxHeight = 220, Stretch = Stretch.Uniform };
                bodyPanel.Children.Add(imgControl);
                _ = Task.Run(async () =>
                {
                    try
                    {
                        using var hc = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
                        byte[] imgBytes = await hc.GetByteArrayAsync(notif.ImageUrl);
                        var bmp = AvaloniaImageHelper.BytesToBitmap(imgBytes);
                        if (bmp != null)
                            await Dispatcher.UIThread.InvokeAsync(() => imgControl.Source = bmp);
                    }
                    catch { }
                });
            }

            bodyPanel.Children.Add(new SelectableTextBlock
            {
                Text = notif.Content,
                TextWrapping = TextWrapping.Wrap,
                Foreground = UiTheme.TextMain,
                FontSize = 13.5,
                LineHeight = 20
            });

            var cbDismiss = new CheckBox
            {
                Content = "Không hiển thị lại thông báo này",
                Foreground = UiTheme.TextMuted
            };

            var btnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Spacing = 10
            };

            if (!string.IsNullOrWhiteSpace(notif.ButtonLink))
            {
                var btnLink = new Button
                {
                    Content = string.IsNullOrWhiteSpace(notif.ButtonText) ? "Xem chi tiết" : notif.ButtonText
                };
                btnLink.Classes.Add("blue");
                btnLink.Click += (_, _) => PlatformHelper.OpenUrl(notif.ButtonLink);
                btnRow.Children.Add(btnLink);
            }

            var btnClose = new Button { Content = "Đóng", MinWidth = 90 };
            btnClose.Classes.Add("gold");
            btnClose.Click += (_, _) =>
            {
                if (cbDismiss.IsChecked == true && !string.IsNullOrWhiteSpace(notif.Signature))
                    LicenseService.MarkNotificationDismissed(notif.Signature);
                win.Close();
            };
            btnRow.Children.Add(btnClose);

            var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
            root.Children.Add(new Border
            {
                Background = UiTheme.BgSidebar,
                BorderBrush = UiTheme.Gold,
                BorderThickness = new Thickness(0, 0, 0, 2),
                Padding = new Thickness(20, 14),
                Child = new TextBlock
                {
                    Text = notif.Title,
                    FontSize = 15,
                    FontWeight = FontWeight.Bold,
                    Foreground = UiTheme.GoldLight
                }
            });

            var scroll = new ScrollViewer { MaxHeight = 400, Content = bodyPanel };
            Grid.SetRow(scroll, 1);
            root.Children.Add(scroll);

            var footer = new Border
            {
                Background = UiTheme.BgSidebar,
                Padding = new Thickness(20, 12),
                Child = new DockPanel
                {
                    Children =
                    {
                        cbDismiss,
                        btnRow
                    }
                }
            };
            DockPanel.SetDock(cbDismiss, Dock.Left);
            DockPanel.SetDock(btnRow, Dock.Right);
            Grid.SetRow(footer, 2);
            root.Children.Add(footer);

            win.Content = root;
            await ShowDialogSafeAsync(win, owner);
        }

        public static async Task ShowExifDetailAsync(Window owner, string filePath)
        {
            var exif = await Task.Run(() => ImageService.ExtractExifMetadata(filePath));
            var sb = new StringBuilder();
            sb.AppendLine($"Tên tệp       : {exif.FileName}");
            sb.AppendLine($"Đường dẫn     : {exif.FilePath}");
            sb.AppendLine($"Kích thước    : {exif.DimensionsText} ({exif.AspectRatioAndOrientationText})");
            sb.AppendLine($"Dung lượng    : {exif.DetailedSizeText}");
            sb.AppendLine($"Màu / DPI     : {exif.ColorAndDpiText}");
            sb.AppendLine("--------------------------------------------------");
            sb.AppendLine($"Máy ảnh       : {exif.EffectiveCamera}");
            if (!string.IsNullOrWhiteSpace(exif.LensModel)) sb.AppendLine($"Ống kính      : {exif.LensModel}");
            if (!string.IsNullOrWhiteSpace(exif.BodySerialNumber)) sb.AppendLine($"Serial máy    : {exif.BodySerialNumber}");
            sb.AppendLine($"Thời gian chụp: {exif.DateText}");
            sb.AppendLine($"Khẩu độ       : {(string.IsNullOrWhiteSpace(exif.ApertureText) ? "-" : exif.ApertureText)}");
            sb.AppendLine($"Tốc độ màn trập: {(string.IsNullOrWhiteSpace(exif.ShutterSpeedText) ? "-" : exif.ShutterSpeedText)}");
            sb.AppendLine($"ISO           : {(string.IsNullOrWhiteSpace(exif.IsoText) ? "-" : exif.IsoText)}");
            sb.AppendLine($"Tiêu cự       : {exif.FullFocalLengthText}");
            if (!string.IsNullOrWhiteSpace(exif.ExposureBiasText)) sb.AppendLine($"Bù trừ sáng   : {exif.ExposureBiasText}");
            if (!string.IsNullOrWhiteSpace(exif.ExposureProgramText)) sb.AppendLine($"Chế độ chụp   : {exif.ExposureProgramText}");
            if (!string.IsNullOrWhiteSpace(exif.MeteringModeText)) sb.AppendLine($"Đo sáng       : {exif.MeteringModeText}");
            if (!string.IsNullOrWhiteSpace(exif.WhiteBalanceText)) sb.AppendLine($"Cân bằng trắng: {exif.WhiteBalanceText}");
            if (!string.IsNullOrWhiteSpace(exif.FlashText)) sb.AppendLine($"Đèn Flash     : {exif.FlashText}");
            if (!string.IsNullOrWhiteSpace(exif.Software)) sb.AppendLine($"Phần mềm      : {exif.Software}");

            await ShowInfoAsync(owner, $"Thông số EXIF — {exif.FileName}", sb.ToString());
        }

        public static async Task ShowDialogSafeAsync(Window win, Window? owner)
        {
            if (owner != null && owner.IsVisible)
            {
                await win.ShowDialog(owner);
            }
            else
            {
                var tcs = new TaskCompletionSource<bool>();
                win.Closed += (_, _) => tcs.TrySetResult(true);
                win.Show();
                await tcs.Task;
            }
        }
    }

    public class BatchRenameDialog : Window
    {
        public string Prefix { get; private set; } = "STUDIO_";
        public int SortMode { get; private set; } = 1; // 1=Name, 2=DateTaken, 3=Size
        public bool Confirmed { get; private set; }

        public BatchRenameDialog()
        {
            Title = "Đổi tên hàng loạt theo cặp RAW + JPG";
            Width = 460;
            Height = 290;
            CanResize = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = UiTheme.BgMain;
            UiTheme.SetWindowIcon(this);

            var txtPrefix = new TextBox { Text = "ALBUM_", Watermark = "Ví dụ: CUOI_2026_" };
            var cmbSort = new ComboBox { SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
            cmbSort.Items.Add("Sắp xếp theo Tên tệp tự nhiên (A → Z)");
            cmbSort.Items.Add("Sắp xếp theo Thời gian chụp / Sửa đổi (Cũ → Mới)");
            cmbSort.Items.Add("Sắp xếp theo Dung lượng tệp (Lớn → Nhỏ)");

            var btnCancel = new Button { Content = "Hủy", MinWidth = 85 };
            btnCancel.Classes.Add("studio");
            btnCancel.Click += (_, _) => { Confirmed = false; Close(); };

            var btnOk = new Button { Content = "Bắt đầu đổi tên", MinWidth = 130 };
            btnOk.Classes.Add("gold");
            btnOk.Click += (_, _) =>
            {
                Prefix = txtPrefix.Text?.Trim() ?? "IMG_";
                SortMode = cmbSort.SelectedIndex + 1;
                Confirmed = true;
                Close();
            };

            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = "Tiền tố tên ảnh mới (giữ nguyên cặp RAW + JPG):", Foreground = UiTheme.TextMain, FontWeight = FontWeight.SemiBold },
                    txtPrefix,
                    new TextBlock { Text = "Thứ tự đánh số (0001, 0002...):", Foreground = UiTheme.TextMain, FontWeight = FontWeight.SemiBold },
                    cmbSort,
                    new TextBlock { Text = "Ví dụ kết quả: ALBUM_0001.JPG & ALBUM_0001.NEF", Foreground = UiTheme.TextMuted, FontSize = 12 },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 10,
                        Margin = new Thickness(0, 12, 0, 0),
                        Children = { btnCancel, btnOk }
                    }
                }
            };
        }
    }

    public class MoveRawDialog : Window
    {
        public int SelectedMode { get; private set; } = 1; // 1=Tach RAW/JPG, 2=Gom theo ma anh, 3=Chi gom RAW le
        public bool CopyInsteadOfMove { get; private set; }
        public string InputText { get; private set; } = "";
        public bool Confirmed { get; private set; }

        public MoveRawDialog()
        {
            Title = "Tách / Lọc & Di chuyển ảnh RAW theo danh sách";
            Width = 540;
            Height = 460;
            CanResize = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = UiTheme.BgMain;
            UiTheme.SetWindowIcon(this);

            var rb1 = new RadioButton { Content = "Tách toàn bộ ảnh RAW sang thư mục con '_ANH_RAW'", IsChecked = true, GroupName = "mode" };
            var rb2 = new RadioButton { Content = "Tách ảnh (RAW + JPG) theo danh sách mã số / tên khách chọn bên dưới", GroupName = "mode" };
            var rb3 = new RadioButton { Content = "Tách ảnh JPG/PNG sang thư mục con '_ANH_JPG'", GroupName = "mode" };

            var txtCodes = new TextBox
            {
                Height = 140,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                Watermark = "Dán danh sách mã ảnh khách gửi (mỗi mã cách nhau bởi dấu phẩy, dấu cách hoặc xuống dòng).\nVí dụ: 0123, 0128, DSC_0450, 0999..."
            };

            var cbCopy = new CheckBox { Content = "Sao chép (Copy) thay vì Di chuyển (giữ nguyên tệp gốc an toàn)", IsChecked = true };

            var btnCancel = new Button { Content = "Hủy", MinWidth = 90 };
            btnCancel.Classes.Add("studio");
            btnCancel.Click += (_, _) => { Confirmed = false; Close(); };

            var btnOk = new Button { Content = "Thực hiện ngay", MinWidth = 130 };
            btnOk.Classes.Add("gold");
            btnOk.Click += (_, _) =>
            {
                SelectedMode = rb1.IsChecked == true ? 1 : (rb2.IsChecked == true ? 2 : 3);
                CopyInsteadOfMove = cbCopy.IsChecked == true;
                InputText = txtCodes.Text ?? "";
                Confirmed = true;
                Close();
            };

            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 10,
                Children =
                {
                    new TextBlock { Text = "Chọn chế độ tách ảnh:", FontWeight = FontWeight.Bold, Foreground = UiTheme.GoldLight, FontSize = 14 },
                    rb1, rb2, rb3,
                    new TextBlock { Text = "Danh sách mã ảnh (khi chọn chế độ 2):", Foreground = UiTheme.TextMuted, Margin = new Thickness(0, 6, 0, 0) },
                    txtCodes,
                    cbCopy,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 10,
                        Margin = new Thickness(0, 12, 0, 0),
                        Children = { btnCancel, btnOk }
                    }
                }
            };
        }
    }

    public class OrphanCleanerDialog : Window
    {
        public List<string> SelectedOrphanFiles { get; private set; } = new();
        public bool MoveToSubfolderInsteadOfDelete { get; private set; } = true;
        public bool Confirmed { get; private set; }

        public OrphanCleanerDialog(List<string> orphanRawFiles)
        {
            Title = $"Dọn dẹp ảnh RAW mồ côi ({orphanRawFiles.Count} tệp)";
            Width = 560;
            Height = 460;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = UiTheme.BgMain;
            UiTheme.SetWindowIcon(this);

            SelectedOrphanFiles = new List<string>(orphanRawFiles);

            var listBox = new ListBox
            {
                Height = 250,
                Background = UiTheme.BgInput,
                ItemsSource = orphanRawFiles.Select(System.IO.Path.GetFileName).ToList()
            };

            var cbMove = new CheckBox
            {
                Content = "Chuyển sang thư mục '_RAW_MO_COI' thay vì xóa",
                IsChecked = true
            };

            var btnCancel = new Button { Content = "Đóng", MinWidth = 90 };
            btnCancel.Classes.Add("studio");
            btnCancel.Click += (_, _) => { Confirmed = false; Close(); };

            var btnGo = new Button { Content = $"Xử lý {orphanRawFiles.Count} tệp RAW mồ côi", MinWidth = 180 };
            btnGo.Classes.Add("gold");
            btnGo.Click += (_, _) =>
            {
                MoveToSubfolderInsteadOfDelete = cbMove.IsChecked == true;
                Confirmed = true;
                Close();
            };

            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 12,
                Children =
                {
                    new TextBlock
                    {
                        Text = $"Phát hiện {orphanRawFiles.Count} tệp RAW không có tệp JPG/PNG đi kèm cùng tên:",
                        FontWeight = FontWeight.SemiBold,
                        Foreground = UiTheme.GoldLight,
                        TextWrapping = TextWrapping.Wrap
                    },
                    listBox,
                    cbMove,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 10,
                        Children = { btnCancel, btnGo }
                    }
                }
            };
        }
    }

    public class RawToJpgDialog : Window
    {
        public bool ExtractTrueJpeg { get; private set; } = true;
        public bool ExportToSubfolder { get; private set; } = true;
        public bool KeepOriginalRaw { get; private set; } = true;
        public bool Confirmed { get; private set; }

        public RawToJpgDialog(int rawCount)
        {
            Title = $"Trích xuất JPG từ {rawCount} ảnh RAW";
            Width = 480;
            Height = 290;
            CanResize = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = UiTheme.BgMain;
            UiTheme.SetWindowIcon(this);

            var cbSub = new CheckBox { Content = "Xuất sang thư mục con '_XUAT_JPG_TU_RAW'", IsChecked = true };
            var cbKeep = new CheckBox { Content = "Giữ nguyên tệp RAW gốc (khuyên dùng)", IsChecked = true };

            var btnCancel = new Button { Content = "Hủy", MinWidth = 90 };
            btnCancel.Classes.Add("studio");
            btnCancel.Click += (_, _) => { Confirmed = false; Close(); };

            var btnOk = new Button { Content = $"Xuất {rawCount} ảnh JPG", MinWidth = 140 };
            btnOk.Classes.Add("gold");
            btnOk.Click += (_, _) =>
            {
                ExtractTrueJpeg = true;
                ExportToSubfolder = cbSub.IsChecked == true;
                KeepOriginalRaw = cbKeep.IsChecked == true;
                Confirmed = true;
                Close();
            };

            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 12,
                Children =
                {
                    new TextBlock
                    {
                        Text = $"Hệ thống sẽ trích xuất ảnh JPEG chất lượng cao (95%) từ {rawCount} tệp RAW (.NEF, .CR3, .CR2, .ARW, .RAF, .DNG...) và tự động xoay đúng chiều EXIF.",
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = UiTheme.TextMain
                    },
                    cbSub,
                    cbKeep,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 10,
                        Margin = new Thickness(0, 14, 0, 0),
                        Children = { btnCancel, btnOk }
                    }
                }
            };
        }
    }

    public class SupportContactDialog : Window
    {
        public SupportContactDialog(string userName = "Khách hàng", string licenseKey = "")
        {
            Title = "Liên hệ & Hỗ trợ kỹ thuật 24/7";
            Width = 510;
            SizeToContent = SizeToContent.Height;
            CanResize = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = UiTheme.BgMain;
            UiTheme.SetWindowIcon(this);

            string safeUser = string.IsNullOrWhiteSpace(userName) ? "Khách hàng" : userName;
            string monoFont = PlatformHelper.IsMacOS ? "Menlo, Monaco, monospace" : "Consolas, monospace";

            var root = new StackPanel();

            // Header bar (identical to Windows V7)
            var header = new Border
            {
                Background = UiTheme.BgSidebar,
                BorderBrush = UiTheme.Border,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(18, 12, 18, 12)
            };
            var hStack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center
            };
            hStack.Children.Add(new PathIcon
            {
                Data = Geometry.Parse("M6.62,10.79C8.06,13.62 10.38,15.94 13.21,17.38L15.41,15.18C15.69,14.9 16.08,14.82 16.43,14.93C17.55,15.3 18.75,15.5 20,15.5A1,1 0 0,1 21,16.5V20A1,1 0 0,1 20,21A17,17 0 0,1 3,4A1,1 0 0,1 4,3H7.5A1,1 0 0,1 8.5,4C8.5,5.25 8.7,6.45 9.07,7.57C9.18,7.92 9.1,8.31 8.82,8.59L6.62,10.79Z"),
                Width = 15,
                Height = 15,
                Foreground = UiTheme.Gold,
                VerticalAlignment = VerticalAlignment.Center
            });
            hStack.Children.Add(new TextBlock
            {
                Text = "LIÊN HỆ & HỖ TRỢ KỸ THUẬT 24/7",
                FontSize = 13.5,
                FontWeight = FontWeight.Bold,
                Foreground = UiTheme.TextMain,
                VerticalAlignment = VerticalAlignment.Center
            });
            header.Child = hStack;
            root.Children.Add(header);

            var body = new StackPanel { Margin = new Thickness(18, 16, 18, 16) };

            // Support Contact Card with 4px Gold Left Accent Bar
            var supportOuter = new Border
            {
                Background = UiTheme.BgCard,
                BorderBrush = UiTheme.Border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Margin = new Thickness(0, 0, 0, 12),
                ClipToBounds = true
            };
            var supportGrid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("4,*")
            };

            var goldBar = new Border { Background = UiTheme.Gold };
            Grid.SetColumn(goldBar, 0);
            supportGrid.Children.Add(goldBar);

            var content = new StackPanel { Margin = new Thickness(14, 12, 14, 14) };

            var rowDev = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                Margin = new Thickness(0, 4, 0, 4)
            };
            var lblDevKey = new TextBlock { Text = "Lập trình viên / Tác giả:", FontSize = 12.5, Foreground = UiTheme.TextMuted };
            var lblDevVal = new TextBlock { Text = "Thanh Toan IT", FontSize = 12.5, FontWeight = FontWeight.Bold, Foreground = UiTheme.TextMain, HorizontalAlignment = HorizontalAlignment.Right };
            Grid.SetColumn(lblDevKey, 0);
            Grid.SetColumn(lblDevVal, 1);
            rowDev.Children.Add(lblDevKey);
            rowDev.Children.Add(lblDevVal);
            content.Children.Add(rowDev);

            var rowPhone = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                Margin = new Thickness(0, 4, 0, 4)
            };
            var lblPhoneKey = new TextBlock { Text = "Hotline / Zalo hỗ trợ:", FontSize = 12.5, Foreground = UiTheme.TextMuted };
            var lblPhoneVal = new TextBlock
            {
                Text = "0788.982.439",
                FontFamily = new FontFamily(monoFont),
                FontSize = 13,
                FontWeight = FontWeight.Bold,
                Foreground = UiTheme.Brush("#4CC2FF"),
                HorizontalAlignment = HorizontalAlignment.Right
            };
            Grid.SetColumn(lblPhoneKey, 0);
            Grid.SetColumn(lblPhoneVal, 1);
            rowPhone.Children.Add(lblPhoneKey);
            rowPhone.Children.Add(lblPhoneVal);
            content.Children.Add(rowPhone);

            var rowFb = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                Margin = new Thickness(0, 4, 0, 12)
            };
            var lblFbKey = new TextBlock { Text = "Facebook hỗ trợ:", FontSize = 12.5, Foreground = UiTheme.TextMuted };
            var lblFbVal = new TextBlock
            {
                Text = "https://www.facebook.com/10007638632869h",
                FontSize = 11.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = UiTheme.TextMain,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(lblFbKey, 0);
            Grid.SetColumn(lblFbVal, 1);
            rowFb.Children.Add(lblFbKey);
            rowFb.Children.Add(lblFbVal);
            content.Children.Add(rowFb);

            var btnGrid = new UniformGrid { Columns = 3 };

            var btnZalo = new Button
            {
                Content = "Nhắn Zalo Hỗ Trợ",
                Padding = new Thickness(8, 6, 8, 6),
                FontSize = 11.5,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 5, 0)
            };
            btnZalo.Classes.Add("blue");
            btnZalo.Click += (_, _) => PlatformHelper.OpenUrl("https://zalo.me/0788982439");

            var btnFb = new Button
            {
                Content = "Mở Facebook Hỗ Trợ",
                Padding = new Thickness(8, 6, 8, 6),
                FontSize = 11.5,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(3, 0, 3, 0)
            };
            btnFb.Classes.Add("studio");
            btnFb.Click += (_, _) => PlatformHelper.OpenUrl("https://www.facebook.com/10007638632869h");

            var btnCopyPhone = new Button
            {
                Content = "Copy SĐT / Zalo",
                Padding = new Thickness(8, 6, 8, 6),
                FontSize = 11.5,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(5, 0, 0, 0)
            };
            btnCopyPhone.Classes.Add("studio");
            btnCopyPhone.Click += async (_, _) =>
            {
                try
                {
                    var top = TopLevel.GetTopLevel(this);
                    if (top?.Clipboard != null)
                        await top.Clipboard.SetTextAsync("0788982439");
                    await ModernDialog.ShowInfoAsync(this, "Đã sao chép", "Đã sao chép số Hotline/Zalo (0788982439) vào Clipboard.");
                }
                catch { }
            };

            btnGrid.Children.Add(btnZalo);
            btnGrid.Children.Add(btnFb);
            btnGrid.Children.Add(btnCopyPhone);
            content.Children.Add(btnGrid);

            Grid.SetColumn(content, 1);
            supportGrid.Children.Add(content);
            supportOuter.Child = supportGrid;
            body.Children.Add(supportOuter);

            // Device HWID & Account Info Box
            string hwid = LicenseService.GetHwid();
            string shortKey = !string.IsNullOrEmpty(licenseKey) && licenseKey.Length > 10
                ? licenseKey[..10] + "..."
                : (string.IsNullOrEmpty(licenseKey) ? "N/A" : licenseKey);

            var hwidCard = new Border
            {
                Background = UiTheme.BgSidebar,
                BorderBrush = UiTheme.Border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(2),
                Padding = new Thickness(12, 9, 12, 9)
            };
            var hwidGrid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto")
            };
            var txtInfo = new SelectableTextBlock
            {
                Text = $"Tài khoản: {safeUser}   |   Key: {shortKey}\nMã thiết bị (HWID): {hwid}",
                FontSize = 11.5,
                Foreground = UiTheme.TextMuted,
                LineHeight = 18,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(txtInfo, 0);
            hwidGrid.Children.Add(txtInfo);

            var btnCopyHwid = new Button
            {
                Content = "Copy HWID",
                Padding = new Thickness(10, 4, 10, 4),
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0)
            };
            btnCopyHwid.Classes.Add("studio");
            btnCopyHwid.Click += async (_, _) =>
            {
                try
                {
                    var top = TopLevel.GetTopLevel(this);
                    if (top?.Clipboard != null)
                        await top.Clipboard.SetTextAsync(hwid);
                    await ModernDialog.ShowInfoAsync(this, "Đã sao chép", "Đã sao chép mã thiết bị (HWID) vào Clipboard để gửi hỗ trợ.");
                }
                catch { }
            };
            Grid.SetColumn(btnCopyHwid, 1);
            hwidGrid.Children.Add(btnCopyHwid);
            hwidCard.Child = hwidGrid;
            body.Children.Add(hwidCard);

            root.Children.Add(body);

            // Footer
            var footer = new Border
            {
                Background = UiTheme.BgSidebar,
                BorderBrush = UiTheme.Border,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(18, 10, 18, 10)
            };
            var closeBtn = new Button
            {
                Content = "Đóng",
                MinWidth = 95,
                HorizontalAlignment = HorizontalAlignment.Right,
                HorizontalContentAlignment = HorizontalAlignment.Center
            };
            closeBtn.Classes.Add("studio");
            closeBtn.Click += (_, _) => Close();
            footer.Child = closeBtn;
            root.Children.Add(footer);

            Content = root;
            KeyDown += (_, e) => { if (e.Key == Key.Escape || e.Key == Key.Enter) Close(); };
        }
    }

    public class SettingsDialog : Window
    {
        public string SelectedScanMode { get; private set; }
        public bool Saved { get; private set; }

        public SettingsDialog(string currentScanMode)
        {
            SelectedScanMode = currentScanMode;
            Title = "Cài đặt hệ thống, Định dạng ảnh & Nhật ký lỗi";
            Width = 680;
            Height = 560;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = UiTheme.BgMain;
            UiTheme.SetWindowIcon(this);

            var tabs = new TabControl { Margin = new Thickness(12) };

            // Tab 1: General & Delete Mode
            var cmbDelete = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            cmbDelete.Items.Add("Thùng rác tạm (_RAC_TAM trong thư mục ảnh — Hoàn tác 1 click)");
            cmbDelete.Items.Add(PlatformHelper.IsMacOS ? "Thùng rác macOS (Trash)" : "Thùng rác hệ thống (Recycle Bin)");
            cmbDelete.Items.Add("Xóa vĩnh viễn khỏi ổ cứng (Cẩn thận)");
            cmbDelete.SelectedIndex = (int)SafeDeleteService.CurrentMode;

            var cmbScan = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            cmbScan.Items.Add("Quét chuyên sâu bằng thị giác máy tính (dHash — tìm ảnh gần giống)");
            cmbScan.Items.Add("Quét siêu tốc bằng mã băm MD5 (chỉ tìm tệp trùng 100%)");
            cmbScan.SelectedIndex = string.Equals(currentScanMode, "fast", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

            var txtRawExts = new TextBox
            {
                Text = string.Join(", ", ImageService.RawExtensions.OrderBy(x => x)),
                TextWrapping = TextWrapping.Wrap,
                Height = 80,
                AcceptsReturn = true
            };

            var txtStdExts = new TextBox
            {
                Text = string.Join(", ", ImageService.StandardExtensions.OrderBy(x => x)),
                TextWrapping = TextWrapping.Wrap,
                Height = 60,
                AcceptsReturn = true
            };

            var btnResetExt = new Button { Content = "Khôi phục danh sách định dạng mặc định" };
            btnResetExt.Classes.Add("studio");
            btnResetExt.Click += (_, _) =>
            {
                ImageService.ResetDefaultExtensions();
                txtRawExts.Text = string.Join(", ", ImageService.RawExtensions.OrderBy(x => x));
                txtStdExts.Text = string.Join(", ", ImageService.StandardExtensions.OrderBy(x => x));
            };

            var generalTab = new TabItem
            {
                Header = "Cài đặt chung",
                Content = new ScrollViewer
                {
                    Padding = new Thickness(12),
                    Content = new StackPanel
                    {
                        Spacing = 12,
                        Children =
                        {
                            new TextBlock { Text = "Chế độ xóa ảnh an toàn:", FontWeight = FontWeight.SemiBold },
                            cmbDelete,
                            new TextBlock { Text = "Chế độ quét ảnh trùng mặc định:", FontWeight = FontWeight.SemiBold },
                            cmbScan,
                            new TextBlock { Text = "Định dạng ảnh RAW hỗ trợ (cách nhau bằng dấu phẩy):", FontWeight = FontWeight.SemiBold },
                            txtRawExts,
                            new TextBlock { Text = "Định dạng ảnh chuẩn hỗ trợ:", FontWeight = FontWeight.SemiBold },
                            txtStdExts,
                            btnResetExt
                        }
                    }
                }
            };
            tabs.Items.Add(generalTab);

            // Tab 2: Error Logs
            var txtLog = new TextBox
            {
                IsReadOnly = true,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                FontFamily = new FontFamily(PlatformHelper.IsMacOS ? "Menlo, Monaco, monospace" : "Consolas, monospace"),
                FontSize = 11.5,
                Text = AppErrorLogService.ExportFormattedReport(),
                Height = 350
            };

            var btnExportLog = new Button { Content = "Xuất file nhật ký (.txt)" };
            btnExportLog.Classes.Add("blue");
            btnExportLog.Click += async (_, _) =>
            {
                string? savePath = await StoragePickerHelper.SaveTextFileAsync(this, "Lưu nhật ký lỗi", $"NikonStudio_Log_{DateTime.Now:yyyyMMdd_HHmm}.txt");
                if (!string.IsNullOrWhiteSpace(savePath))
                {
                    File.WriteAllText(savePath, AppErrorLogService.ExportFormattedReport(), Encoding.UTF8);
                    await ModernDialog.ShowInfoAsync(this, "Đã xuất nhật ký", $"Đã lưu tại:\n{savePath}");
                }
            };

            var btnClearLog = new Button { Content = "Xóa nhật ký" };
            btnClearLog.Classes.Add("danger");
            btnClearLog.Click += (_, _) =>
            {
                AppErrorLogService.ClearLogs();
                txtLog.Text = AppErrorLogService.ExportFormattedReport();
            };

            var logTab = new TabItem
            {
                Header = $"Nhật ký ({AppErrorLogService.GetErrorCount()})",
                Content = new StackPanel
                {
                    Margin = new Thickness(12),
                    Spacing = 10,
                    Children =
                    {
                        txtLog,
                        new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Spacing = 10,
                            Children = { btnExportLog, btnClearLog }
                        }
                    }
                }
            };
            tabs.Items.Add(logTab);

            var btnCancel = new Button { Content = "Hủy", MinWidth = 90 };
            btnCancel.Classes.Add("studio");
            btnCancel.Click += (_, _) => { Saved = false; Close(); };

            var btnSave = new Button { Content = "Lưu cài đặt", MinWidth = 120 };
            btnSave.Classes.Add("gold");
            btnSave.Click += (_, _) =>
            {
                SafeDeleteService.CurrentMode = (SafeDeleteMode)Math.Clamp(cmbDelete.SelectedIndex, 0, 2);
                SelectedScanMode = cmbScan.SelectedIndex == 1 ? "fast" : "deep";

                var parsedRaw = (txtRawExts.Text ?? "")
                    .Split(new[] { ',', ';', ' ', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => x.StartsWith('.') ? x.ToLowerInvariant() : "." + x.ToLowerInvariant())
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (parsedRaw.Count > 0) ImageService.RawExtensions = parsedRaw;

                var parsedStd = (txtStdExts.Text ?? "")
                    .Split(new[] { ',', ';', ' ', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => x.StartsWith('.') ? x.ToLowerInvariant() : "." + x.ToLowerInvariant())
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (parsedStd.Count > 0) ImageService.StandardExtensions = parsedStd;

                ImageService.SavePersistedSettings(SelectedScanMode);
                Saved = true;
                Close();
            };

            var root = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
            Grid.SetRow(tabs, 0);
            root.Children.Add(tabs);

            var footer = new Border
            {
                Background = UiTheme.BgSidebar,
                Padding = new Thickness(16, 10),
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 10,
                    Children = { btnCancel, btnSave }
                }
            };
            Grid.SetRow(footer, 1);
            root.Children.Add(footer);

            Content = root;
        }
    }

    public static class FaceOverlayRenderer
    {
        public static void Render(Canvas overlayCanvas, Image hostImage, FaceQualityAnalysisResult? analysis)
        {
            overlayCanvas.Children.Clear();
            if (analysis == null || !analysis.Analyzed || analysis.Faces.Count == 0 ||
                analysis.AnalyzedWidth <= 0 || analysis.AnalyzedHeight <= 0)
                return;

            double cw = hostImage.Bounds.Width;
            double ch = hostImage.Bounds.Height;
            if (cw <= 1 || ch <= 1) return;

            double scaleX = cw / analysis.AnalyzedWidth;
            double scaleY = ch / analysis.AnalyzedHeight;

            foreach (var f in analysis.Faces)
            {
                string strokeHex = f.IsBlinking ? "#EF4444" : (f.IsHeadTurned || f.IsGazeAverted || !f.HasFullFeatures ? "#F59E0B" : "#2EA043");
                var strokeBrush = UiTheme.Brush(strokeHex);

                double x = Math.Max(0, f.BoxX * scaleX);
                double y = Math.Max(0, f.BoxY * scaleY);
                double w = Math.Max(12, f.BoxW * scaleX);
                double h = Math.Max(12, f.BoxH * scaleY);

                var rect = new Rectangle
                {
                    Width = w,
                    Height = h,
                    Stroke = strokeBrush,
                    StrokeThickness = 2.2,
                    Fill = Brushes.Transparent
                };
                Canvas.SetLeft(rect, x);
                Canvas.SetTop(rect, y);
                overlayCanvas.Children.Add(rect);

                var badge = new Border
                {
                    Background = UiTheme.Brush("#CC141418"),
                    BorderBrush = strokeBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(3),
                    Padding = new Thickness(5, 2),
                    Child = new TextBlock
                    {
                        Text = f.StatusLabel,
                        Foreground = strokeBrush,
                        FontSize = 10.5,
                        FontWeight = FontWeight.SemiBold
                    }
                };
                Canvas.SetLeft(badge, x);
                Canvas.SetTop(badge, Math.Max(0, y - 22));
                overlayCanvas.Children.Add(badge);
            }
        }
    }

    public class ImageViewerWindow : Window
    {
        private readonly string _filePath;
        private readonly Image _img;
        private readonly TextBlock _lblInfo;
        private double _zoom = 1.0;

        public ImageViewerWindow(string filePath)
        {
            _filePath = filePath;
            Title = $"Xem ảnh — {System.IO.Path.GetFileName(filePath)}";
            Width = 1120;
            Height = 760;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = UiTheme.Brush("#101012");
            UiTheme.SetWindowIcon(this);

            _img = new Image { Stretch = Stretch.Uniform };
            _lblInfo = new TextBlock { Text = "Đang tải ảnh...", Foreground = UiTheme.TextMuted, VerticalAlignment = VerticalAlignment.Center };

            var btnZoomIn = new Button { Content = "Phóng to (+)" };
            btnZoomIn.Classes.Add("studio");
            btnZoomIn.Click += (_, _) => SetZoom(_zoom * 1.25);

            var btnZoomOut = new Button { Content = "Thu nhỏ (-)" };
            btnZoomOut.Classes.Add("studio");
            btnZoomOut.Click += (_, _) => SetZoom(_zoom / 1.25);

            var btnReset = new Button { Content = "Vừa màn hình" };
            btnReset.Classes.Add("studio");
            btnReset.Click += (_, _) => SetZoom(1.0);

            var btnExif = new Button { Content = "Xem EXIF" };
            btnExif.Classes.Add("gold");
            btnExif.Click += async (_, _) => await ModernDialog.ShowExifDetailAsync(this, _filePath);

            var btnReveal = new Button { Content = PlatformHelper.IsMacOS ? "Mở trong Finder" : "Mở thư mục" };
            btnReveal.Classes.Add("blue");
            btnReveal.Click += (_, _) => PlatformHelper.RevealFileInExplorer(_filePath);

            var topBar = new Border
            {
                Background = UiTheme.BgSidebar,
                Padding = new Thickness(14, 8),
                Child = new DockPanel
                {
                    Children =
                    {
                        _lblInfo,
                        new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            HorizontalAlignment = HorizontalAlignment.Right,
                            Spacing = 8,
                            Children = { btnZoomOut, btnReset, btnZoomIn, btnExif, btnReveal }
                        }
                    }
                }
            };

            var scroll = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = _img
            };

            var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
            Grid.SetRow(topBar, 0);
            Grid.SetRow(scroll, 1);
            root.Children.Add(topBar);
            root.Children.Add(scroll);
            Content = root;

            KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape) Close();
                else if (e.Key == Key.OemPlus || e.Key == Key.Add) SetZoom(_zoom * 1.25);
                else if (e.Key == Key.OemMinus || e.Key == Key.Subtract) SetZoom(_zoom / 1.25);
                else if (e.Key == Key.D0) SetZoom(1.0);
            };

            Opened += async (_, _) => await LoadAsync();
        }

        private void SetZoom(double z)
        {
            _zoom = Math.Clamp(z, 0.25, 6.0);
            if (_zoom <= 1.01 && _zoom >= 0.99)
            {
                _img.Width = double.NaN;
                _img.Height = double.NaN;
                _img.Stretch = Stretch.Uniform;
            }
            else if (_img.Source is Bitmap bmp)
            {
                _img.Stretch = Stretch.Uniform;
                _img.Width = bmp.PixelSize.Width * _zoom;
                _img.Height = bmp.PixelSize.Height * _zoom;
            }
        }

        private async Task LoadAsync()
        {
            var (bmp, w, h) = await Task.Run(() => AvaloniaImageHelper.LoadPreviewBitmap(_filePath, 2400));
            if (bmp != null)
            {
                _img.Source = bmp;
                var fi = new FileInfo(_filePath);
                _lblInfo.Text = $"{fi.Name}  •  {w}×{h} px  •  {fi.Length / (1024.0 * 1024.0):F2} MB";
            }
            else
            {
                _lblInfo.Text = $"Không thể giải mã xem trước tệp: {System.IO.Path.GetFileName(_filePath)}";
            }
        }
    }
}

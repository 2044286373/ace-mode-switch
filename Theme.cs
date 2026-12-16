using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml;
using Microsoft.Win32;

namespace LocalAceSwitch
{
    // All UI objects, including the live brushes used by generated rows, belong to the UI thread.
    internal static class Theme
    {
        internal static bool? ForceDark = null;
        private static bool dark = ReadPreference();
        internal static bool Dark { get { return ForceDark ?? dark; } }

        private static readonly Dictionary<string, string> Night =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "White", "#1B252E" }, { "#FFFFFF", "#1B252E" },
            { "#F4F7F9", "#111920" }, { "#172D3C", "#EFF5F8" },
            { "#233E50", "#E7F0F6" }, { "#294353", "#E1ECF2" },
            { "#445E6C", "#BFD0DC" }, { "#526879", "#B1C4D2" },
            { "#596D7E", "#ACBFCD" }, { "#647B8B", "#A4B8C8" },
            { "#8FA5B1", "#93AABC" }, { "#9AADB9", "#839AAC" },
            { "#DCE4E9", "#374753" }, { "#CBD7DF", "#495C69" },
            { "#E8EFF2", "#32404C" }, { "#B6C6CD", "#708696" },
            { "#00776B", "#5BD9C1" }, { "#00796F", "#08766B" },
            { "#00685F", "#057E72" }, { "#ADE9D9", "#B3F3E6" },
            { "#EAF5F2", "#203F40" }, { "#F8FDFB", "#1E3439" },
            { "#478F8B", "#49B8AA" }, { "#68ADA4", "#53BDAF" },
            { "#ECF9F6", "#153734" }, { "#D4F1E9", "#22514A" },
            { "#006356", "#94F3DD" }, { "#FEEDD6", "#533A1F" },
            { "#96500C", "#FFD08B" }, { "#A5500A", "#FFBC70" },
            { "#2475CC", "#70B8FF" }, { "#2874B7", "#70B8FF" },
            { "#EFF6FF", "#182F47" }, { "#DBEAFF", "#204365" },
            { "#576F7D", "#9EB0BC" }, { "#DEE6EB", "#35434F" },
            { "#E9EEF2", "#283640" }
        };
        private static readonly Dictionary<string, SolidColorBrush> Live =
            new Dictionary<string, SolidColorBrush>(StringComparer.OrdinalIgnoreCase);
        private static readonly object Applied = new object();
        private static bool pending;

        private static bool ReadPreference()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false))
                    return key != null && Object.Equals(key.GetValue("AppsUseLightTheme"), 0);
            }
            catch (UnauthorizedAccessException) { }
            catch (System.Security.SecurityException) { }
            catch (IOException) { }
            return false;
        }

        private static Color Resolve(string light)
        {
            string contrast;
            string html = Dark && Night.TryGetValue(light, out contrast) ? contrast : light;
            return (Color)ColorConverter.ConvertFromString(html);
        }

        internal static Brush ColorOf(string html)
        {
            SolidColorBrush brush;
            if (!Live.TryGetValue(html, out brush))
                Live[html] = brush = new SolidColorBrush(Resolve(html));
            return brush;
        }

        private static string Key(string html) { return "AceColor_" + html.TrimStart('#').ToUpperInvariant(); }

        // Turn only brush values into resource references before WPF seals the styles and templates.
        // This keeps selection, keyboard focus and open sheets intact when the preference changes.
        internal static Window Load(Stream xaml)
        {
            var doc = new XmlDocument { XmlResolver = null };
            using (var reader = XmlReader.Create(xaml, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit }))
                doc.Load(reader);
            foreach (XmlElement element in doc.GetElementsByTagName("*"))
            {
                if (element.LocalName == "RadioButton" && !element.HasAttribute("Foreground"))
                    element.SetAttribute("Foreground", "{DynamicResource AceRadioText}");
                foreach (XmlAttribute attr in element.Attributes)
                {
                    string property = element.LocalName == "Setter" && attr.LocalName == "Value"
                        ? element.GetAttribute("Property") : attr.LocalName;
                    switch (property)
                    {
                        case "Foreground": case "TextElement.Foreground": case "Background":
                        case "BorderBrush": case "Stroke": case "Fill": break;
                        default: continue;
                    }
                    string key;
                    switch (attr.Value)
                    {
                        case "{StaticResource Accent}":
                            key = property == "Background" || element.GetAttribute("Tag") == "Primary"
                                ? Key("#00796F") : "Accent";
                            break;
                        case "{StaticResource Muted}": key = "Muted"; break;
                        case "{StaticResource Hairline}": key = "Hairline"; break;
                        case "White":
                            // The logo dots and primary button text stay white on both backgrounds.
                            if (element.GetAttribute("Name") == "Check") key = "AceCheck";
                            else if (property == "Background" || element.GetAttribute("Name") == "Ring") key = Key("White");
                            else continue;
                            break;
                        default:
                            if (!Night.ContainsKey(attr.Value)) continue;
                            key = Key(attr.Value);
                            break;
                    }
                    attr.Value = "{DynamicResource " + key + "}";
                }
            }
            var window = (Window)XamlReader.Parse(doc.OuterXml);
            Apply(window);
            return window;
        }

        private static void Paint(Window window)
        {
            var resources = window.Resources;
            foreach (string html in Night.Keys)
                resources[Key(html)] = new SolidColorBrush(Resolve(html));
            resources["Accent"] = new SolidColorBrush(Resolve(Dark ? "#00776B" : "#00796F"));
            resources["Muted"] = resources[Key("#596D7E")];
            resources["Hairline"] = resources[Key("#DCE4E9")];
            resources["AceRadioText"] = Dark ? resources[Key("#172D3C")] : SystemColors.ControlTextBrush;
            resources["AceCheck"] = Dark ? resources[Key("#F4F7F9")] : Brushes.White;
            if (!resources.Contains(typeof(ToolTip)))
            {
                var tip = new Style(typeof(ToolTip));
                tip.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension(Key("#172D3C"))));
                tip.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension(Key("White"))));
                tip.Setters.Add(new Setter(Control.BorderBrushProperty, new DynamicResourceExtension(Key("#CBD7DF"))));
                resources[typeof(ToolTip)] = tip;
            }
            SetCaption(new WindowInteropHelper(window).Handle);
        }

        internal static void Apply(Window window)
        {
            if (window.Resources.Contains(Applied)) return;
            Refresh();
            window.Resources[Applied] = true;
            if (window.Background == Brushes.White) window.Background = ColorOf("White");
            Paint(window);
            window.Activated += delegate { Refresh(); };
            if (new WindowInteropHelper(window).Handle == IntPtr.Zero)
                window.SourceInitialized += delegate { Attach(window); };
            else Attach(window);
        }

        internal static void Refresh()
        {
            bool next = ForceDark ?? ReadPreference();
            if (next == dark) return;
            dark = next;
            foreach (var pair in Live)
                if (!pair.Value.IsFrozen) pair.Value.Color = Resolve(pair.Key);
            var app = Application.Current;
            if (app != null)
                foreach (Window window in app.Windows)
                    if (window.Resources.Contains(Applied)) Paint(window);
        }

        private static void Attach(Window window)
        {
            var handle = new WindowInteropHelper(window).Handle;
            var source = HwndSource.FromHwnd(handle);
            if (source != null) source.AddHook(OnMessage);
            SetCaption(handle);
        }

        private static IntPtr OnMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            // WM_SETTINGCHANGE and WM_THEMECHANGED can arrive in bursts for every open sheet.
            if ((message == 0x001A || message == 0x031A) && !pending)
            {
                pending = true;
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate {
                    pending = false;
                    Refresh();
                }));
            }
            return IntPtr.Zero;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int length);

        private static void SetCaption(IntPtr handle)
        {
            if (handle == IntPtr.Zero) return;
            int enabled = Dark ? 1 : 0;
            // Older systems can decline DWMWA_USE_IMMERSIVE_DARK_MODE. Keep their default chrome.
            try { DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int)); }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }
    }
}

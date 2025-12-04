using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Tesseract;

namespace ScreenTranslator
{
    public partial class MainWindow : Window
    {
        // Global hotkey: Ctrl + Alt + T
        private const int HOTKEY_ID = 9000;
        private const uint MOD_ALT = 0x0001;
        private const uint MOD_CONTROL = 0x0002;
        private const uint VK_T = 0x54;
        private const int WM_HOTKEY = 0x0312;

        private HwndSource _source;
        private static readonly HttpClient _httpClient = new HttpClient();
        private TesseractEngine _engine;

        // Path to tessdata and languages we enabled
        private const string TessdataPath = @"C:\tessdata";
        private const string Languages = "eng+chi_sim+vie"; // English + Chinese (Simplified) + Vietnamese

        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        public MainWindow()
        {
            InitializeComponent();

            try
            {
                _engine = new TesseractEngine(TessdataPath, Languages, EngineMode.Default);
                StatusText.Text = "OCR ready.";
            }
            catch (Exception ex)
            {
                StatusText.Text = "Tesseract init error: " + ex.Message;
            }
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);

            var helper = new WindowInteropHelper(this);
            _source = HwndSource.FromHwnd(helper.Handle);
            _source.AddHook(HwndHook);

            // Register Ctrl + Alt + T
            if (!RegisterHotKey(helper.Handle, HOTKEY_ID, MOD_CONTROL | MOD_ALT, VK_T))
            {
                StatusText.Text = "Failed to register hotkey.";
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            var helper = new WindowInteropHelper(this);
            UnregisterHotKey(helper.Handle, HOTKEY_ID);

            if (_source != null)
            {
                _source.RemoveHook(HwndHook);
                _source = null;
            }

            _engine?.Dispose();
            base.OnClosed(e);
        }

        private IntPtr HwndHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_HOTKEY && wParam.ToInt32() == HOTKEY_ID)
            {
                _ = HandleHotkeyAsync();
                handled = true;
            }

            return IntPtr.Zero;
        }

        private async Task HandleHotkeyAsync()
        {
            await Dispatcher.InvokeAsync(async () =>
            {
                StatusText.Text = "Processing clipboard image...";

                if (_engine == null)
                {
                    StatusText.Text = "OCR engine not initialized.";
                    return;
                }

                var image = Clipboard.GetImage();
                if (image == null)
                {
                    StatusText.Text = "Clipboard has no image. Use Win+Shift+S first.";
                    return;
                }

                string tempFile = Path.Combine(Path.GetTempPath(), "screen_ocr.png");

                try
                {
                    // Save clipboard image to temp PNG
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(image));
                    using (var fs = new FileStream(tempFile, FileMode.Create, FileAccess.Write))
                    {
                        encoder.Save(fs);
                    }

                    // OCR with Tesseract
                    string text;
                    using (var pix = Pix.LoadFromFile(tempFile))
                    using (var page = _engine.Process(pix))
                    {
                        text = page.GetText()?.Trim() ?? string.Empty;
                    }

                    OriginalBox.Text = text;

                    if (string.IsNullOrWhiteSpace(text))
                    {
                        StatusText.Text = "OCR produced no text.";
                        return;
                    }

                    // Translation
                    string target = string.IsNullOrWhiteSpace(TargetLangTextBox.Text)
                        ? "vi"
                        : TargetLangTextBox.Text.Trim();

                    StatusText.Text = $"Translating → {target} ...";

                    string translated = await TranslateAsync(text, target);
                    TranslatedBox.Text = translated;

                    StatusText.Text = "Done.";
                }
                catch (Exception ex)
                {
                    StatusText.Text = "Error: " + ex.Message;
                }
                finally
                {
                    try
                    {
                        if (File.Exists(tempFile))
                            File.Delete(tempFile);
                    }
                    catch
                    {
                        // ignore
                    }
                }
            });
        }

        private async Task<string> TranslateAsync(string text, string targetLang)
        {
            if (string.IsNullOrWhiteSpace(text))
                return string.Empty;

            var data = new Dictionary<string, string>
            {
                ["q"] = text,
                ["source"] = "auto",
                ["target"] = targetLang,
                ["format"] = "text"
            };

            using var content = new FormUrlEncodedContent(data);

            try
            {
                // Demo: public LibreTranslate instance (use your own / paid API in production)
                var response = await _httpClient.PostAsync("https://libretranslate.de/translate", content);
                response.EnsureSuccessStatusCode();

                string json = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("translatedText", out var prop))
                {
                    return prop.GetString() ?? string.Empty;
                }

                return "[Unexpected translation response]";
            }
            catch (Exception ex)
            {
                return "[Translation error: " + ex.Message + "]";
            }
        }
    }
}

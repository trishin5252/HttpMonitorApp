using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace HttpMonitorApp
{
    public partial class MainWindow : Window
    {
        // ===== HTTP SERVER =====
        private HttpListener? _listener;
        private bool _isServerRunning = false;
        private DateTime _serverStartTime;
        private DispatcherTimer? _uptimeTimer;

        // ===== STATISTICS =====
        private int _totalRequests = 0;
        private int _getRequests = 0;
        private int _postRequests = 0;
        private double _totalResponseTime = 0;

        // ===== LOAD CHART DATA =====
        private List<int> _requestsPerMinute = new List<int>();
        private DateTime _lastMinuteCheck;
        private int _requestsThisMinute = 0;

        // ===== LOGS =====
        private List<string> _allLogs = new List<string>();

        // ===== MESSAGES STORAGE =====
        private List<MessageData> _messages = new List<MessageData>();
        private int _messageIdCounter = 0;

        public MainWindow()
        {
            InitializeComponent();
            InitializeUptimeTimer();
            _lastMinuteCheck = DateTime.Now;
        }

        private void InitializeUptimeTimer()
        {
            _uptimeTimer = new DispatcherTimer();
            _uptimeTimer.Interval = TimeSpan.FromSeconds(1);
            _uptimeTimer.Tick += (s, e) => UpdateUptime();
        }

        private void UpdateUptime()
        {
            if (_isServerRunning)
            {
                TimeSpan uptime = DateTime.Now - _serverStartTime;
                txtUptime.Text = uptime.ToString(@"hh\:mm\:ss");

                // Обновляем график каждую минуту
                if ((DateTime.Now - _lastMinuteCheck).TotalMinutes >= 1)
                {
                    _requestsPerMinute.Add(_requestsThisMinute);
                    _requestsThisMinute = 0;
                    _lastMinuteCheck = DateTime.Now;
                    UpdateLoadChart();
                }
            }
            else
            {
                txtUptime.Text = "00:00:00";
            }
        }

        // ===== SERVER START/STOP =====

        private async void BtnStartServer_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                int port = int.Parse(txtPort.Text);
                _listener = new HttpListener();
                _listener.Prefixes.Add($"http://localhost:{port}/");
                _listener.Start();

                _isServerRunning = true;
                _serverStartTime = DateTime.Now;
                _uptimeTimer?.Start();

                btnStartServer.IsEnabled = false;
                btnStopServer.IsEnabled = true;
                txtPort.IsEnabled = false;
                txtServerStatus.Text = "Запущен";
                txtServerStatus.Foreground = Brushes.Green;
                txtStatusBar.Text = $"Сервер запущен на http://localhost:{port}";

                await Task.Run(() => ProcessRequests());

                MessageBox.Show($"Сервер запущен на порту {port}", "Успех",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (HttpListenerException ex)
            {
                MessageBox.Show($"Ошибка запуска сервера: {ex.Message}\n\n" +
                               $"Попробуйте:\n1. Другой порт (5000, 8081)\n2. Запуск от администратора",
                    "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка: {ex.Message}", "Ошибка",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void ProcessRequests()
        {
            while (_isServerRunning)
            {
                try
                {
                    HttpListenerContext context = await _listener.GetContextAsync();
                    await Task.Run(() => HandleRequest(context));
                }
                catch { /* Игнорируем при остановке */ }
            }
        }

        private void HandleRequest(HttpListenerContext context)
        {
            HttpListenerRequest request = context.Request;
            HttpListenerResponse response = context.Response;
            Stopwatch stopwatch = Stopwatch.StartNew();
            string method = request.HttpMethod;
            string url = request.Url.PathAndQuery;

            try
            {
                if (method == "GET")
                {
                    HandleGetRequest(context, request, response);
                    _getRequests++;
                }
                else if (method == "POST")
                {
                    HandlePostRequest(context, request, response);
                    _postRequests++;
                }
                else
                {
                    response.StatusCode = 405;
                    response.StatusDescription = "Method Not Allowed";
                }

                _totalRequests++;
                _requestsThisMinute++;
                UpdateStatistics();

                stopwatch.Stop();
                _totalResponseTime += stopwatch.ElapsedMilliseconds;
                AddLog(method, url, response.StatusCode, stopwatch.Elapsed);
            }
            catch
            {
                stopwatch.Stop();
                response.StatusCode = 500;
                AddLog(method, url, 500, stopwatch.Elapsed);
            }
            finally
            {
                response.Close();
            }
        }

        private void HandleGetRequest(HttpListenerContext context, HttpListenerRequest request, HttpListenerResponse response)
        {
            string responseData;

            if (request.Url.PathAndQuery == "/api/status")
            {
                var status = new
                {
                    status = "running",
                    totalRequests = _totalRequests,
                    getRequests = _getRequests,
                    postRequests = _postRequests,
                    uptime = (DateTime.Now - _serverStartTime).TotalSeconds,
                    messagesCount = _messages.Count
                };
                responseData = JsonConvert.SerializeObject(status, Formatting.Indented);
                response.ContentType = "application/json";
            }
            else if (request.Url.PathAndQuery == "/api/messages")
            {
                responseData = JsonConvert.SerializeObject(_messages, Formatting.Indented);
                response.ContentType = "application/json";
            }
            else
            {
                responseData = $"HTTP Monitor Server\nTime: {DateTime.Now}\nEndpoint: {request.Url.PathAndQuery}";
                response.ContentType = "text/plain";
            }

            byte[] buffer = Encoding.UTF8.GetBytes(responseData);
            response.ContentLength64 = buffer.Length;
            response.OutputStream.Write(buffer, 0, buffer.Length);
        }

        private void HandlePostRequest(HttpListenerContext context, HttpListenerRequest request, HttpListenerResponse response)
        {
            using (StreamReader reader = new StreamReader(request.InputStream, request.ContentEncoding))
            {
                string requestBody = reader.ReadToEnd();

                if (request.Url.PathAndQuery == "/api/messages")
                {
                    try
                    {
                        var messageData = JsonConvert.DeserializeObject<dynamic>(requestBody);
                        int messageId = ++_messageIdCounter;

                        var message = new MessageData
                        {
                            Id = messageId,
                            Text = messageData?.message?.ToString() ?? "No message",
                            Timestamp = DateTime.Now
                        };

                        _messages.Add(message);

                        var responseData = new
                        {
                            success = true,
                            messageId = messageId,
                            timestamp = message.Timestamp.ToString("yyyy-MM-dd HH:mm:ss")
                        };

                        string json = JsonConvert.SerializeObject(responseData, Formatting.Indented);
                        byte[] buffer = Encoding.UTF8.GetBytes(json);
                        response.ContentType = "application/json";
                        response.ContentLength64 = buffer.Length;
                        response.OutputStream.Write(buffer, 0, buffer.Length);
                        response.StatusCode = 201;
                    }
                    catch
                    {
                        // Исправление ошибок 400: корректный ответ при ошибке парсинга
                        var errorData = new { success = false, error = "Invalid JSON format" };
                        string json = JsonConvert.SerializeObject(errorData, Formatting.Indented);
                        byte[] buffer = Encoding.UTF8.GetBytes(json);
                        response.ContentType = "application/json";
                        response.ContentLength64 = buffer.Length;
                        response.OutputStream.Write(buffer, 0, buffer.Length);
                        response.StatusCode = 400;
                    }
                }
                else
                {
                    response.StatusCode = 404;
                    response.StatusDescription = "Not Found";
                }
            }
        }

        private void BtnStopServer_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                _isServerRunning = false;
                _uptimeTimer?.Stop();

                if (_listener != null)
                {
                    _listener.Stop();
                    _listener.Close();
                    _listener = null;
                }

                btnStartServer.IsEnabled = true;
                btnStopServer.IsEnabled = false;
                txtPort.IsEnabled = true;
                txtServerStatus.Text = "Остановлен";
                txtServerStatus.Foreground = Brushes.Red;
                txtStatusBar.Text = "Сервер остановлен";

                MessageBox.Show("Сервер остановлен", "Информация",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка: {ex.Message}", "Ошибка",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // ===== STATISTICS & CHART =====

        private void UpdateStatistics()
        {
            Dispatcher.Invoke(() =>
            {
                txtTotalRequests.Text = _totalRequests.ToString();
                txtGetRequests.Text = _getRequests.ToString();
                txtPostRequests.Text = _postRequests.ToString();

                // Обновляем ProgressBar графика
                if (_totalRequests > 0)
                {
                    pbGetRequests.Value = Math.Min(100, (_getRequests * 100.0) / _totalRequests);
                    pbPostRequests.Value = Math.Min(100, (_postRequests * 100.0) / _totalRequests);
                }
            });
        }

        // ГРАФИК НАГРУЗКИ (по методичке!)
        private void UpdateLoadChart()
        {
            Dispatcher.Invoke(() =>
            {
                spRequestHistory.Children.Clear();

                if (_requestsPerMinute.Count == 0) return;

                int maxRequests = _requestsPerMinute.Max();
                if (maxRequests == 0) maxRequests = 1;

                for (int i = 0; i < _requestsPerMinute.Count; i++)
                {
                    int requests = _requestsPerMinute[i];
                    double percentage = (requests * 100.0) / maxRequests;

                    var progressBar = new ProgressBar
                    {
                        Height = 20,
                        Maximum = 100,
                        Value = percentage,
                        Margin = new Thickness(0, 2, 0, 2),
                        Foreground = Brushes.SteelBlue,
                        Width = 300
                    };

                    var textBlock = new TextBlock
                    {
                        Text = $"Минута {i + 1}: {requests} запрос(ов)",
                        Margin = new Thickness(10, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center
                    };

                    var stackPanel = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Children = { progressBar, textBlock }
                    };

                    spRequestHistory.Children.Add(stackPanel);
                }
            });
        }

        // ===== LOGGING =====

        private void AddLog(string method, string url, int status, TimeSpan duration)
        {
            Dispatcher.Invoke(() =>
            {
                var logText = $"[{DateTime.Now:HH:mm:ss}] {method,-4} {url,-40} → {status} ({duration.TotalMilliseconds:F0}ms)";
                _allLogs.Add(logText);
                ApplyLogFilter();

                if (lstLogs.Items.Count > 0)
                {
                    lstLogs.ScrollIntoView(lstLogs.Items[lstLogs.Items.Count - 1]);
                }
            });
        }

        private void ApplyLogFilter()
        {
            var selectedItem = (ComboBoxItem?)cmbLogFilter.SelectedItem;
            string filter = selectedItem?.Content?.ToString() ?? "Все запросы";

            if (lstLogs == null) return;

            lstLogs.Items.Clear();

            foreach (var log in _allLogs)
            {
                if (filter == "Все запросы")
                {
                    lstLogs.Items.Add(log);
                }
                else if (filter == "GET" && log.Contains(" GET "))
                {
                    lstLogs.Items.Add(log);
                }
                else if (filter == "POST" && log.Contains(" POST "))
                {
                    lstLogs.Items.Add(log);
                }
            }
        }

        private void CmbLogFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            ApplyLogFilter();
        }

        // СОХРАНЕНИЕ ЛОГОВ В ФАЙЛ (по методичке!)
        private void BtnSaveLogs_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string fileName = $"logs_{DateTime.Now:yyyyMMdd_HHmmss}.txt";
                string fullPath = Path.Combine(Directory.GetCurrentDirectory(), fileName);

                File.WriteAllLines(fullPath, _allLogs);

                MessageBox.Show($"Логи сохранены:\n{fullPath}\n\nВсего записей: {_allLogs.Count}",
                    "Успех", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка сохранения: {ex.Message}", "Ошибка",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // ===== HTTP CLIENT =====

        private async void BtnSendRequest_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string url = txtClientUrl.Text;
                var selectedMethod = (ComboBoxItem?)cmbMethod.SelectedItem;
                string method = selectedMethod?.Content?.ToString() ?? "GET";
                string requestBody = txtRequestBody.Text;

                txtStatusBar.Text = "Отправка запроса...";

                using (HttpClient client = new HttpClient())
                {
                    HttpResponseMessage response;

                    if (method == "GET")
                    {
                        response = await client.GetAsync(url);
                    }
                    else
                    {
                        var content = new StringContent(requestBody, Encoding.UTF8, "application/json");
                        response = await client.PostAsync(url, content);
                    }

                    string responseBody = await response.Content.ReadAsStringAsync();
                    txtResponse.Text = $"Status: {response.StatusCode} ({(int)response.StatusCode})\n\n{responseBody}";
                    txtStatusBar.Text = $"Запрос выполнен: {response.StatusCode}";
                }
            }
            catch (Exception ex)
            {
                txtResponse.Text = $"Error: {ex.Message}";
                txtStatusBar.Text = "Ошибка выполнения запроса";
            }
        }
    }

    // ===== МОДЕЛЬ ДАННЫХ =====
    public class MessageData
    {
        public int Id { get; set; }
        public string Text { get; set; } = string.Empty;
        public DateTime Timestamp { get; set; }
    }
}
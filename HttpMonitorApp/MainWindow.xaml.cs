using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace HttpMonitorApp
{
    public partial class MainWindow : Window
    {
        // HTTP Server
        private HttpListener? _listener;
        private bool _isServerRunning = false;
        private DateTime _serverStartTime;
        private DispatcherTimer? _uptimeTimer;

        // Statistics
        private int _totalRequests = 0;
        private int _getRequests = 0;
        private int _postRequests = 0;

        // Logs
        private List<string> _allLogs = new List<string>();

        // Messages storage
        private ObservableCollection<Message> _messages = new ObservableCollection<Message>();
        private int _messageIdCounter = 0;

        public MainWindow()
        {
            InitializeComponent();
            InitializeUptimeTimer();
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
            }
            else
            {
                txtUptime.Text = "00:00:00";
            }
        }

        // ===== СЕРВЕР =====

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
                txtServerStatus.Foreground = System.Windows.Media.Brushes.Green;
                txtStatusBar.Text = $"Сервер запущен на http://localhost:{port}";

                await Task.Run(() => ProcessRequests());

                MessageBox.Show($"Сервер запущен на порту {port}\n\n" +
                               $"Проверьте в браузере: http://localhost:{port}/api/status",
                    "Успех", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (HttpListenerException ex)
            {
                MessageBox.Show($"Ошибка запуска сервера: {ex.Message}\n\n" +
                               $"Возможные решения:\n" +
                               $"1. Попробуйте другой порт (например, 5000 или 8081)\n" +
                               $"2. Запустите Visual Studio от имени администратора\n" +
                               $"3. Проверьте, не занят ли порт другой программой",
                    "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка запуска сервера: {ex.Message}", "Ошибка",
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
                catch
                {
                    // Игнорируем ошибки при остановке сервера
                }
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
                UpdateStatistics();

                stopwatch.Stop();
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
                responseData = JsonConvert.SerializeObject(status, Newtonsoft.Json.Formatting.Indented);
                response.ContentType = "application/json";
            }
            else if (request.Url.PathAndQuery == "/api/messages")
            {
                responseData = JsonConvert.SerializeObject(_messages, Newtonsoft.Json.Formatting.Indented);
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

                        var message = new Message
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
                            timestamp = message.Timestamp.ToString("yyyy-MM-dd HH:mm:ss"),
                            message = "Message saved successfully"
                        };

                        string json = JsonConvert.SerializeObject(responseData, Newtonsoft.Json.Formatting.Indented);
                        byte[] buffer = Encoding.UTF8.GetBytes(json);
                        response.ContentType = "application/json";
                        response.ContentLength64 = buffer.Length;
                        response.OutputStream.Write(buffer, 0, buffer.Length);
                        response.StatusCode = 201;
                    }
                    catch (Exception ex)
                    {
                        var errorData = new { success = false, error = ex.Message };
                        string json = JsonConvert.SerializeObject(errorData, Newtonsoft.Json.Formatting.Indented);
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
                txtServerStatus.Foreground = System.Windows.Media.Brushes.Red;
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

        // ===== ЛОГИРОВАНИЕ =====

        private void AddLog(string method, string url, int status, TimeSpan duration)
        {
            Dispatcher.Invoke(() =>
            {
                var logText = $"[{DateTime.Now:HH:mm:ss}] {method} {url} - {status} ({duration.TotalMilliseconds:F0}ms)";
                _allLogs.Add(logText);
                ApplyLogFilter();

                if (lstLogs.Items.Count > 0)
                {
                    lstLogs.ScrollIntoView(lstLogs.Items[lstLogs.Items.Count - 1]);
                }
            });
        }

        private void UpdateStatistics()
        {
            Dispatcher.Invoke(() =>
            {
                txtTotalRequests.Text = _totalRequests.ToString();
                txtGetRequests.Text = _getRequests.ToString();
                txtPostRequests.Text = _postRequests.ToString();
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

        private void BtnSaveLogs_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string fileName = $"logs_{DateTime.Now:yyyyMMdd_HHmmss}.txt";
                File.WriteAllLines(fileName, _allLogs);
                MessageBox.Show($"Логи сохранены: {fileName}\nВсего записей: {_allLogs.Count}",
                    "Успех", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка: {ex.Message}", "Ошибка",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // ===== КЛИЕНТ =====

        private async void BtnSendRequest_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string url = txtClientUrl.Text;
                var selectedMethod = (ComboBoxItem?)cmbMethod.SelectedItem;
                string method = selectedMethod?.Content?.ToString() ?? "GET";
                string requestBody = txtRequestBody.Text;

                txtStatusBar.Text = "Отправка запроса...";
                btnStartServer.IsEnabled = false;
                btnStopServer.IsEnabled = false;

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

                btnStartServer.IsEnabled = !_isServerRunning;
                btnStopServer.IsEnabled = _isServerRunning;
            }
            catch (Exception ex)
            {
                txtResponse.Text = $"Error: {ex.Message}";
                txtStatusBar.Text = "Ошибка выполнения запроса";
                btnStartServer.IsEnabled = !_isServerRunning;
                btnStopServer.IsEnabled = _isServerRunning;
            }
        }
    }

    // ===== МОДЕЛИ ДАННЫХ =====

    public class Message
    {
        public int Id { get; set; }
        public string Text { get; set; } = string.Empty;
        public DateTime Timestamp { get; set; }
    }
}
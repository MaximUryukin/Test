using Beko.Logger.FileLogger;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using System.Configuration;
using System.Globalization;
using System.Reflection.Emit;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Beko_Deep_Picture
{
    public partial class MainWindow : Window
    {
        private readonly string _connectionString =
            "Data Source=brkirsqldb2;Initial Catalog=BekoLLCSQL;User ID=app_WmDeepPic;Password=6e5f603247a61d89625127f3f67836a7!;Pooling=False;MultipleActiveResultSets=False;Encrypt=True;TrustServerCertificate=True;Application Name=\"SQL Server Management Studio\";Command Timeout=0";

        private ILogger _logger;
        private Beko.Scanners.Ip.SickScanner _scanner;
        private string _previousBarcode = string.Empty;
        private Beko.OpcUa.OpcUa _opcUa;

        public MainWindow()
        {
            InitializeComponent();
            ConfigureLogging();
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            _logger.LogInformation("Окно загружено. Начинается инициализация сканера.");
            InitSick();
            InitOpcUa();
        }

        private void InitOpcUa()
        {
            try
            {
                _opcUa = new Beko.OpcUa.OpcUa(endPoint: "Brkir140v:49320", Beko.OpcUa.ShaType.SHA2);
                _opcUa.OnConnectionChange += OpcUa_OnConnectionChange;
                _opcUa.RegisterSubscription<byte>("ns=2;s=AZZ02.S7-317.VisualControl.IsHere", OpcIsHere);
                _opcUa.Run();

                _logger.LogInformation("OPC UA клиент запущен.");
            }
            catch (Exception ex)
            {
                _logger.LogError($"Ошибка инициализации OPC UA: {ex.Message}");
            }
        }

        private void OpcUa_OnConnectionChange(bool isConnected)
        {
            Dispatcher.Invoke(() =>
            {
                if (isConnected)
                    _logger.LogInformation("OPC UA: подключение установлено.");
                else
                    _logger.LogWarning("OPC UA: соединение потеряно.");
            });
        }

        private void OpcIsHere(byte newValue)
        {
            Dispatcher.Invoke(() =>
            {
                if (newValue == 0)
                {
                    gLabel.Text = string.Empty;
                    gLabel2.Text = string.Empty;
                    gLabel3.Text = string.Empty;
                    newModelBarcode.Visibility = Visibility.Collapsed;

                    var img = (Image)FindName("backgroundImage");
                    if (img != null)
                        img.Source = new BitmapImage(new Uri("/Resources/image.png", UriKind.Relative));
                }
                else if (newValue == 1)
                {
                    var img = (Image)FindName("backgroundImage");
                    if (img != null)
                        img.Source = new BitmapImage(new Uri("/Resources/Untitled.png", UriKind.Relative));
                }
            });

            _logger.LogInformation($"OPC UA: IsHere = {newValue}");
        }

        private void ConfigureLogging()
        {
            var factory = LoggerFactory.Create(builder =>
            {
                builder.AddFileLog();
            });

            _logger = factory.CreateLogger<MainWindow>();
            _logger.LogInformation("Приложение запущено. Logger инициализирован.");
        }

        private void InitSick()
        {
            try
            {
                var scannerIp = ConfigurationManager.AppSettings["ScannerIP"];
                var scannerPort = ConfigurationManager.AppSettings["ScannerPort"];

                if (string.IsNullOrWhiteSpace(scannerIp))
                {
                    _logger.LogWarning("Параметр ScannerIP не задан в конфигурации.");
                    SetConnectionStatus(false);
                    return;
                }

                if (string.IsNullOrWhiteSpace(scannerPort))
                {
                    _logger.LogWarning("Параметр ScannerPort не задан в конфигурации.");
                    SetConnectionStatus(false);
                    return;
                }

                _logger.LogInformation($"Попытка подключения к сканеру: {scannerIp}:{scannerPort}");
                _scanner = new Beko.Scanners.Ip.SickScanner($"{scannerIp}:{scannerPort}", logger: _logger);

                _scanner.DataReceived += Ipscanner_DataReceived;
                _scanner.ConnectionChanged += MySick_OnConnectionChange;

                try
                {
                    _scanner.Connect();
                    _logger.LogInformation("Попытка подключения к сканеру выполнена.");
                }
                catch (Exception ex)
                {
                    _logger.LogError($"Ошибка подключения к сканеру: {ex.Message}");
                    SetConnectionStatus(false);
                    return;
                }

                if (_scanner.IsConnected)
                {
                    _scanner.StartReading();
                    _logger.LogInformation("Сканер подключён и начал чтение данных.");
                    SetConnectionStatus(true);
                }
                else
                {
                    _logger.LogWarning("Сканер не подключён.");
                    SetConnectionStatus(false);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Критическая ошибка при инициализации сканера: {ex.Message}");
                SetConnectionStatus(false);
            }
        }

        private void Ipscanner_DataReceived(string obj)
        {
            _logger.LogInformation($"Получены данные от сканера: {obj}");

            string barcode = GetBarcodeFromDB(obj);
            if (string.IsNullOrEmpty(barcode))
            {
                _logger.LogError($"Не удалось получить модель 73.. по CS.. для {obj}");
            }

            string product = !string.IsNullOrEmpty(barcode)
                ? GetproductFromDB(barcode)
                : string.Empty;

            if (string.IsNullOrEmpty(product))
            {
                _logger.LogWarning($"Не найдена модель WR.. по 73..");
            }

            bool isNewBarcode;

            if (string.IsNullOrEmpty(_previousBarcode))
            {
                isNewBarcode = false;
            }
            else
            {
                isNewBarcode = !string.Equals(barcode, _previousBarcode, StringComparison.Ordinal);
            }

            _previousBarcode = barcode;

            Dispatcher.Invoke(() =>
            {
                gLabel.Text = obj;
                gLabel2.Text = barcode;
                gLabel3.Text = product;

                newModelBarcode.Visibility = isNewBarcode ? Visibility.Visible : Visibility.Collapsed;
            });

            _logger.LogInformation($"Данные в интерфейсе обновлены: DUMMYNUM={obj}, BARCODE={barcode}, PRODUCT={product}");
        }

        private string GetBarcodeFromDB(string dummyNum)
        {
            try
            {
                using (var connection = new SqlConnection(_connectionString))
                {
                    connection.Open();
                    _logger.LogInformation($"Подключение к БД установлено для запроса модели 73.. (DUMMYNUM={dummyNum}).");

                    string query = @"
                        SELECT SUBSTRING([BARCODE], 1, 10) 
                        FROM [T_KKTS_FIXEDBARCODE]
                        WHERE [LOCATION] = 125
                          AND [DUMMYNUM] = (
                              SELECT TOP (1) [DUMMYNUM]
                              FROM [T_KKTS_FIXEDBARCODE]
                              WHERE BARCODE = @dummyNum
                          )";

                    using (var command = new SqlCommand(query, connection))
                    {
                        command.Parameters.AddWithValue("@dummyNum", dummyNum);
                        var result = command.ExecuteScalar();

                        if (result != null)
                        {
                            var barcode = result.ToString();
                            _logger.LogInformation($"Модель найдена в БД: {barcode} (для DUMMYNUM={dummyNum})");
                            return barcode;
                        }
                        else
                        {
                            _logger.LogWarning($"Модель не найдена в БД для DUMMYNUM={dummyNum}");
                            return string.Empty;
                        }
                    }
                }
            }
            catch (SqlException sqlEx)
            {
                _logger.LogError($"SQL-ошибка при запросе модели 73..: {sqlEx.Message}");
                return string.Empty;
            }
            catch (Exception ex)
            {
                _logger.LogError($"Неожиданная ошибка при запросе модели 73.. из БД: {ex.Message}");
                return string.Empty;
            }
        }

        private string GetproductFromDB(string barcode)
        {
            try
            {
                using (var connection = new SqlConnection(_connectionString))
                {
                    connection.Open();
                    _logger.LogInformation($"Подключение к БД установлено для запроса модели WR.. (BARCODE={barcode}).");

                    string query = @"
                        SELECT [SHORTNAME]
                        FROM [BekoLLCSQL].[dbo].[PRODUCT]
                        WHERE PRODUCT = @barcode";

                    using (var command = new SqlCommand(query, connection))
                    {
                        command.Parameters.AddWithValue("@barcode", barcode);
                        var result = command.ExecuteScalar();

                        if (result != null)
                        {
                            var product = result.ToString();
                            _logger.LogInformation($"Модель найдена в БД: {product} (для BARCODE={barcode})");
                            return product;
                        }
                        else
                        {
                            _logger.LogWarning($"Модель не найдена в БД для BARCODE={barcode}");
                            return string.Empty;
                        }
                    }
                }
            }
            catch (SqlException sqlEx)
            {
                _logger.LogError($"SQL-ошибка при запросе модели WR..: {sqlEx.Message}");
                return string.Empty;
            }
            catch (Exception ex)
            {
                _logger.LogError($"Неожиданная ошибка при запросе модели WR.. из БД: {ex.Message}");
                return string.Empty;
            }
        }

        private void MySick_OnConnectionChange(bool isConnected)
        {
            Dispatcher.Invoke(() =>
            {
                SetConnectionStatus(isConnected);
                if (isConnected)
                {
                    _logger.LogInformation("Статус сканера: ПОДКЛЮЧЁН.");
                }
                else
                {
                    _logger.LogInformation("Статус сканера: ОТКЛЮЧЁН.");
                }
            });
        }

        private void SetConnectionStatus(bool isConnected)
        {
            gLabelSick.Foreground = isConnected ? Brushes.Green : Brushes.Red;
        }
    }
}
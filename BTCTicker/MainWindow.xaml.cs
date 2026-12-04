using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace BTCTicker
{
  public partial class MainWindow : Window
  {
    private const int MaxHistoryPoints = 24 * 60;
    private static readonly HttpClient HttpClient = new();
    private static readonly CultureInfo FrenchCulture = CultureInfo.GetCultureInfo("fr-FR");
    private static readonly TradingPair[] TradingPairs =
    [
      new("BTC/EUR", "BTC-EUR", "BITCOIN / EURO", "€", "EUR"),
      new("BTC/DOL", "BTC-USD", "BITCOIN / DOLLAR", "$", "USD")
    ];

    private readonly DispatcherTimer _refreshTimer = new()
    {
      Interval = TimeSpan.FromMinutes(1)
    };
    private readonly CancellationTokenSource _lifetimeCancellation = new();
    private readonly List<PricePoint> _history = [];
    private TradingPair _selectedPair = TradingPairs[0];
    private bool _isRefreshing;
    private bool _refreshPending;
    private string? _settingsLoadError;

    public MainWindow()
    {
      InitializeComponent();

      var settings = LoadSettings();
      _selectedPair = TradingPairs.FirstOrDefault(pair => pair.ProductId == settings.ProductId)
        ?? TradingPairs[0];
      PairComboBox.ItemsSource = TradingPairs;
      PairComboBox.SelectedItem = _selectedPair;
      UpdatePairDisplay(_selectedPair);

      RefreshIntervalComboBox.SelectedIndex = settings.RefreshIntervalSeconds == 1 ? 0 : 1;
      _refreshTimer.Interval = TimeSpan.FromSeconds(settings.RefreshIntervalSeconds);
      RefreshIntervalComboBox.SelectionChanged += RefreshIntervalComboBox_SelectionChanged;
      PairComboBox.SelectionChanged += PairComboBox_SelectionChanged;

      _refreshTimer.Tick += async (_, _) => await RefreshPriceAsync();
      Loaded += (_, _) =>
      {
        _refreshTimer.Start();
        _ = RefreshPriceAsync();
        if (_settingsLoadError is not null)
        {
          ShowError(_settingsLoadError);
        }
      };
      Closed += (_, _) =>
      {
        _refreshTimer.Stop();
        _lifetimeCancellation.Cancel();
        _lifetimeCancellation.Dispose();
      };
    }

    private void RefreshIntervalComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
      if (RefreshIntervalComboBox.SelectedItem is not ComboBoxItem item ||
          !int.TryParse(item.Tag?.ToString(), CultureInfo.InvariantCulture, out var seconds))
      {
        return;
      }

      _refreshTimer.Stop();
      _refreshTimer.Interval = TimeSpan.FromSeconds(seconds);
      if (IsLoaded)
      {
        _refreshTimer.Start();
        if (_isRefreshing)
        {
          _refreshPending = true;
        }
        else
        {
          _ = RefreshPriceAsync();
        }
      }

      SaveSettings();
    }

    private void PairComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
      if (PairComboBox.SelectedItem is not TradingPair pair || pair == _selectedPair)
      {
        return;
      }

      _selectedPair = pair;
      UpdatePairDisplay(pair);
      _history.Clear();
      PriceText.Text = "--";
      StatusText.Text = "Changement de paire…";
      StatusText.Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184));
      RenderChart();

      if (_isRefreshing)
      {
        _refreshPending = true;
      }
      else if (IsLoaded)
      {
        _ = RefreshPriceAsync();
      }

      SaveSettings();
    }

    private void UpdatePairDisplay(TradingPair pair)
    {
      PairTitle.Text = pair.Title;
      CurrencySymbol.Text = $" {pair.Symbol}";
    }

    private async Task RefreshPriceAsync()
    {
      if (_isRefreshing)
      {
        return;
      }

      _isRefreshing = true;
      var selectedPair = _selectedPair;
      StatusText.Text = "Récupération du cours…";
      StatusText.Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184));

      try
      {
        var response = await HttpClient.GetFromJsonAsync<CoinbasePriceResponse>(
          $"https://api.coinbase.com/v2/prices/{selectedPair.ProductId}/spot",
          _lifetimeCancellation.Token);
        var amount = response?.Data?.Amount;
        if (!decimal.TryParse(amount, NumberStyles.Number, CultureInfo.InvariantCulture, out var price) || price <= 0)
        {
          throw new InvalidDataException($"La réponse de Coinbase ne contient pas de cours {selectedPair.ProductId} valide.");
        }

        if (selectedPair != _selectedPair)
        {
          _refreshPending = true;
          return;
        }

        var point = new PricePoint(DateTimeOffset.Now, price);
        _history.Add(point);
        if (_history.Count > MaxHistoryPoints)
        {
          _history.RemoveAt(0);
        }

        PriceText.Text = price.ToString("N2", FrenchCulture);
        RenderChart();
        try
        {
          await SavePriceAsync(selectedPair, point, _lifetimeCancellation.Token);
          if (selectedPair == _selectedPair)
          {
            var interval = (RefreshIntervalComboBox.SelectedItem as ComboBoxItem)?.Content?.ToString();
            StatusText.Text = $"Mis à jour à {point.Timestamp.ToString("HH:mm:ss", FrenchCulture)} · intervalle : {interval}";
          }
        }
        catch (IOException ex)
        {
          if (selectedPair == _selectedPair)
          {
            ShowError($"Cours récupéré, mais enregistrement JSON impossible : {ex.Message}");
          }
        }
        catch (UnauthorizedAccessException ex)
        {
          if (selectedPair == _selectedPair)
          {
            ShowError($"Cours récupéré, mais accès au fichier JSON refusé : {ex.Message}");
          }
        }
      }
      catch (OperationCanceledException) when (_lifetimeCancellation.IsCancellationRequested)
      {
      }
      catch (HttpRequestException ex)
      {
        if (selectedPair == _selectedPair)
        {
          ShowError($"Erreur réseau : {ex.Message}");
        }
      }
      catch (TaskCanceledException)
      {
        if (selectedPair == _selectedPair)
        {
          ShowError("La demande a expiré. Nouvel essai dans une minute.");
        }
      }
      catch (JsonException ex)
      {
        if (selectedPair == _selectedPair)
        {
          ShowError($"Réponse invalide de Coinbase : {ex.Message}");
        }
      }
      catch (InvalidDataException ex)
      {
        if (selectedPair == _selectedPair)
        {
          ShowError(ex.Message);
        }
      }
      finally
      {
        _isRefreshing = false;
        if (_refreshPending && !_lifetimeCancellation.IsCancellationRequested)
        {
          _refreshPending = false;
          _ = RefreshPriceAsync();
        }
      }
    }

    private static async Task SavePriceAsync(
      TradingPair pair,
      PricePoint point,
      CancellationToken cancellationToken)
    {
      var filePath = System.IO.Path.Combine(AppContext.BaseDirectory, $"{pair.ProductId}.jsonl");
      var record = new SavedPriceRecord(point.Timestamp, pair.ProductId, pair.Currency, point.Price);
      var jsonLine = JsonSerializer.Serialize(record) + Environment.NewLine;
      await File.AppendAllTextAsync(filePath, jsonLine, cancellationToken);
    }

    private AppSettings LoadSettings()
    {
      var defaultSettings = new AppSettings(TradingPairs[0].ProductId, 60);
      try
      {
        var json = File.ReadAllText(GetSettingsFilePath());
        var settings = JsonSerializer.Deserialize<AppSettings>(json);
        if (settings is not null &&
            settings.ProductId is not null &&
            TradingPairs.Any(pair => pair.ProductId == settings.ProductId) &&
            settings.RefreshIntervalSeconds is 1 or 60)
        {
          return settings;
        }

        _settingsLoadError = "Le fichier settings.json contient des valeurs invalides. Les valeurs par défaut sont utilisées.";
      }
      catch (FileNotFoundException)
      {
        return defaultSettings;
      }
      catch (DirectoryNotFoundException)
      {
        return defaultSettings;
      }
      catch (IOException ex)
      {
        _settingsLoadError = $"Impossible de lire settings.json : {ex.Message}";
      }
      catch (UnauthorizedAccessException ex)
      {
        _settingsLoadError = $"Accès à settings.json refusé : {ex.Message}";
      }
      catch (JsonException ex)
      {
        _settingsLoadError = $"Le fichier settings.json est invalide : {ex.Message}";
      }

      return defaultSettings;
    }

    private void SaveSettings()
    {
      if (RefreshIntervalComboBox.SelectedItem is not ComboBoxItem intervalItem ||
          !int.TryParse(intervalItem.Tag?.ToString(), CultureInfo.InvariantCulture, out var intervalSeconds))
      {
        return;
      }

      var settings = new AppSettings(_selectedPair.ProductId, intervalSeconds);
      var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
      try
      {
        File.WriteAllText(GetSettingsFilePath(), json);
      }
      catch (IOException ex)
      {
        ShowError($"Impossible d'enregistrer settings.json : {ex.Message}");
      }
      catch (UnauthorizedAccessException ex)
      {
        ShowError($"Accès à settings.json refusé : {ex.Message}");
      }
    }

    private static string GetSettingsFilePath()
    {
      return System.IO.Path.Combine(AppContext.BaseDirectory, "settings.json");
    }

    private void ShowError(string message)
    {
      StatusText.Text = message;
      StatusText.Foreground = new SolidColorBrush(Color.FromRgb(248, 113, 113));
    }

    private void ChartCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
      RenderChart();
    }

    private void RenderChart()
    {
      ChartCanvas.Children.Clear();
      if (_history.Count == 0)
      {
        AddText("Le graphique apparaîtra après la première récupération du cours.",
          0, ChartCanvas.ActualHeight / 2 - 9, ChartCanvas.ActualWidth,
          HorizontalAlignment.Center, Color.FromRgb(148, 163, 184));
        return;
      }

      var width = ChartCanvas.ActualWidth;
      var height = ChartCanvas.ActualHeight;
      const double left = 76;
      const double right = 18;
      const double top = 18;
      const double bottom = 34;
      var plotWidth = width - left - right;
      var plotHeight = height - top - bottom;
      if (plotWidth <= 0 || plotHeight <= 0)
      {
        return;
      }

      var minPrice = _history.Min(point => point.Price);
      var maxPrice = _history.Max(point => point.Price);
      if (minPrice == maxPrice)
      {
        var padding = Math.Max(minPrice * 0.01m, 1m);
        minPrice -= padding;
        maxPrice += padding;
      }

      var priceRange = maxPrice - minPrice;
      for (var i = 0; i <= 4; i++)
      {
        var y = top + plotHeight * i / 4;
        var price = maxPrice - priceRange * i / 4;

        ChartCanvas.Children.Add(new Line
        {
          X1 = left,
          X2 = left + plotWidth,
          Y1 = y,
          Y2 = y,
          Stroke = new SolidColorBrush(Color.FromRgb(39, 51, 72)),
          StrokeThickness = 1
        });
        AddText($"{price.ToString("N0", FrenchCulture)} {_selectedPair.Symbol}", 0, y - 9, left - 10,
          HorizontalAlignment.Right, Color.FromRgb(148, 163, 184));
      }

      var points = new PointCollection();
      for (var i = 0; i < _history.Count; i++)
      {
        var x = _history.Count == 1
          ? left + plotWidth / 2
          : left + plotWidth * i / (_history.Count - 1);
        var y = top + (double)((maxPrice - _history[i].Price) / priceRange) * plotHeight;
        points.Add(new Point(x, y));
      }

      if (points.Count > 1)
      {
        ChartCanvas.Children.Add(new Polyline
        {
          Points = points,
          Stroke = new SolidColorBrush(Color.FromRgb(56, 189, 248)),
          StrokeThickness = 2.5,
          StrokeLineJoin = PenLineJoin.Round
        });
      }

      var lastPoint = points[^1];
      var marker = new Ellipse
      {
        Width = 9,
        Height = 9,
        Fill = new SolidColorBrush(Color.FromRgb(56, 189, 248)),
        Stroke = new SolidColorBrush(Color.FromRgb(17, 26, 43)),
        StrokeThickness = 2
      };
      ChartCanvas.Children.Add(marker);
      Canvas.SetLeft(marker, lastPoint.X - 4.5);
      Canvas.SetTop(marker, lastPoint.Y - 4.5);

      AddText(_history[0].Timestamp.ToString("HH:mm", FrenchCulture),
        left, height - bottom + 8, 60, HorizontalAlignment.Left, Color.FromRgb(148, 163, 184));
      AddText(_history[^1].Timestamp.ToString("HH:mm", FrenchCulture),
        left + plotWidth - 60, height - bottom + 8, 60,
        HorizontalAlignment.Right, Color.FromRgb(148, 163, 184));
    }

    private void AddText(string text, double left, double top, double width,
      HorizontalAlignment alignment, Color color)
    {
      var label = new TextBlock
      {
        Text = text,
        Width = width,
        FontSize = 11,
        TextAlignment = alignment == HorizontalAlignment.Right
          ? TextAlignment.Right
          : alignment == HorizontalAlignment.Center ? TextAlignment.Center : TextAlignment.Left,
        Foreground = new SolidColorBrush(color),
        TextTrimming = TextTrimming.CharacterEllipsis
      };
      ChartCanvas.Children.Add(label);
      Canvas.SetLeft(label, left);
      Canvas.SetTop(label, top);
    }

    private sealed class CoinbasePriceResponse
    {
      public CoinbasePriceData? Data { get; init; }
    }

    private sealed class CoinbasePriceData
    {
      public string? Amount { get; init; }
    }

    private sealed record PricePoint(DateTimeOffset Timestamp, decimal Price);

    private sealed record SavedPriceRecord(DateTimeOffset Timestamp, string ProductId, string Currency, decimal Price);

    private sealed record TradingPair(string DisplayName, string ProductId, string Title, string Symbol, string Currency);

    private sealed record AppSettings(string ProductId, int RefreshIntervalSeconds);
  }
}

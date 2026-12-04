using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Resources;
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
    private const int MaxRenderedHistoryPoints = 1440;
    private const int CompactHistoryThreshold = MaxRenderedHistoryPoints * 2;
    private static readonly int[] RefreshIntervals = [1, 5, 10, 60];
    private static readonly HttpClient HttpClient = new();
    private static readonly ResourceManager StringResources =
      new("BTCTicker.Strings", typeof(MainWindow).Assembly);
    private static readonly LanguageOption[] Languages =
    [
      new("Français", "fr-FR"),
      new("English", "en"),
      new("Español", "es"),
      new("Deutsch", "de")
    ];
    private static readonly TradingPair[] TradingPairs =
    [
      new("BTC/EUR", "BTC-EUR", "PairTitleEur", "€", "EUR"),
      new("BTC/USD", "BTC-USD", "PairTitleUsd", "$", "USD")
    ];

    private readonly DispatcherTimer _refreshTimer = new()
    {
      Interval = TimeSpan.FromMinutes(1)
    };
    private readonly CancellationTokenSource _lifetimeCancellation = new();
    private readonly SemaphoreSlim _historyFileSemaphore = new(1, 1);
    private readonly List<PricePoint> _history = [];
    private CancellationTokenSource? _historyLoadCancellation;
    private TradingPair _selectedPair = TradingPairs[0];
    private LanguageOption _selectedLanguage = Languages[0];
    private CultureInfo _currentCulture = CultureInfo.GetCultureInfo("fr-FR");
    private bool _isRefreshing;
    private bool _isLoadingHistory;
    private bool _refreshPending;
    private string? _settingsLoadErrorKey;
    private string? _settingsLoadErrorDetail;

    public MainWindow()
    {
      InitializeComponent();

      var settings = LoadSettings();
      _selectedPair = TradingPairs.FirstOrDefault(pair => pair.ProductId == settings.ProductId)
        ?? TradingPairs[0];
      _selectedLanguage = Languages.FirstOrDefault(language => language.CultureName == settings.Language)
        ?? Languages[0];
      _currentCulture = CultureInfo.GetCultureInfo(_selectedLanguage.CultureName);

      PairComboBox.ItemsSource = TradingPairs;
      PairComboBox.SelectedItem = _selectedPair;
      LanguageComboBox.ItemsSource = Languages;
      LanguageComboBox.SelectedItem = _selectedLanguage;

      RefreshIntervalComboBox.SelectedIndex = Array.IndexOf(RefreshIntervals, settings.RefreshIntervalSeconds);
      _refreshTimer.Interval = TimeSpan.FromSeconds(settings.RefreshIntervalSeconds);
      ApplyLocalization();

      RefreshIntervalComboBox.SelectionChanged += RefreshIntervalComboBox_SelectionChanged;
      PairComboBox.SelectionChanged += PairComboBox_SelectionChanged;
      LanguageComboBox.SelectionChanged += LanguageComboBox_SelectionChanged;

      _refreshTimer.Tick += async (_, _) => await RefreshPriceAsync();
      Loaded += async (_, _) =>
      {
        await LoadHistoryAsync(_selectedPair);
        if (_lifetimeCancellation.IsCancellationRequested)
        {
          return;
        }

        _refreshTimer.Start();
        _ = RefreshPriceAsync();
        if (_settingsLoadErrorKey is not null)
        {
          var message = GetText(_settingsLoadErrorKey);
          if (_settingsLoadErrorDetail is not null)
          {
            message = string.Format(_currentCulture, message, _settingsLoadErrorDetail);
          }
          ShowError(message);
        }
      };
      Closed += (_, _) =>
      {
        _refreshTimer.Stop();
        _historyLoadCancellation?.Cancel();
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
      StatusText.Text = GetText("StatusPairChanged");
      StatusText.Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184));
      RenderChart();

      if (IsLoaded)
      {
        _refreshPending = true;
        _ = LoadHistoryAsync(pair);
      }

      SaveSettings();
    }

    private void LanguageComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
      if (LanguageComboBox.SelectedItem is not LanguageOption language || language == _selectedLanguage)
      {
        return;
      }

      _selectedLanguage = language;
      _currentCulture = CultureInfo.GetCultureInfo(language.CultureName);
      ApplyLocalization();
      if (_history.Count > 0)
      {
        PriceText.Text = _history[^1].Price.ToString("N2", _currentCulture);
      }
      SaveSettings();
    }

    private void ApplyLocalization()
    {
      Title = GetText("WindowTitle");
      LanguageLabel.Text = GetText("LanguageLabel");
      RefreshIntervalLabel.Text = GetText("RefreshIntervalLabel");
      PairLabel.Text = GetText("PairLabel");
      HistoryLabel.Text = GetText("HistoryLabel");

      ((ComboBoxItem)RefreshIntervalComboBox.Items[0]).Content = GetText("IntervalSecond");
      ((ComboBoxItem)RefreshIntervalComboBox.Items[1]).Content = GetText("IntervalFiveSeconds");
      ((ComboBoxItem)RefreshIntervalComboBox.Items[2]).Content = GetText("IntervalTenSeconds");
      ((ComboBoxItem)RefreshIntervalComboBox.Items[3]).Content = GetText("IntervalMinute");

      UpdatePairDisplay(_selectedPair);
      StatusText.Text = _history.Count > 0
        ? FormatUpdatedStatus(_history[^1])
        : GetText(_isRefreshing ? "StatusFetching" : "StatusConnecting");
      StatusText.Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184));
      RenderChart();
    }

    private void UpdatePairDisplay(TradingPair pair)
    {
      PairTitle.Text = GetText(pair.TitleResourceKey);
      CurrencySymbol.Text = $" {pair.Symbol}";
    }

    private string GetText(string key)
    {
      return StringResources.GetString(key, _currentCulture)
        ?? throw new InvalidOperationException($"Missing localization resource: {key}");
    }

    private string FormatUpdatedStatus(PricePoint point)
    {
      var interval = (RefreshIntervalComboBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? string.Empty;
      return string.Format(
        _currentCulture,
        GetText("StatusUpdated"),
        point.Timestamp.ToString("T", _currentCulture),
        interval);
    }

    private async Task RefreshPriceAsync()
    {
      if (_isRefreshing)
      {
        return;
      }

      if (_isLoadingHistory)
      {
        _refreshPending = true;
        return;
      }

      _isRefreshing = true;
      var selectedPair = _selectedPair;
      StatusText.Text = GetText("StatusFetching");
      StatusText.Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184));

      try
      {
        var response = await HttpClient.GetFromJsonAsync<CoinbasePriceResponse>(
          $"https://api.coinbase.com/v2/prices/{selectedPair.ProductId}/spot",
          _lifetimeCancellation.Token);
        var amount = response?.Data?.Amount;
        if (!decimal.TryParse(amount, NumberStyles.Number, CultureInfo.InvariantCulture, out var price) || price <= 0)
        {
          throw new InvalidDataException(string.Format(
            _currentCulture,
            GetText("StatusInvalidPrice"),
            selectedPair.ProductId));
        }

        if (selectedPair != _selectedPair)
        {
          _refreshPending = true;
          return;
        }

        var point = new PricePoint(DateTimeOffset.Now, price);
        AddHistoryPoint(_history, point);

        PriceText.Text = price.ToString("N2", _currentCulture);
        RenderChart();
        try
        {
          await SavePriceAsync(selectedPair, point, _lifetimeCancellation.Token);
          if (selectedPair == _selectedPair)
          {
            StatusText.Text = FormatUpdatedStatus(point);
          }
        }
        catch (IOException ex)
        {
          if (selectedPair == _selectedPair)
          {
            ShowError(string.Format(_currentCulture, GetText("StatusSavePriceError"), ex.Message));
          }
        }
        catch (UnauthorizedAccessException ex)
        {
          if (selectedPair == _selectedPair)
          {
            ShowError(string.Format(_currentCulture, GetText("StatusSavePriceAccessError"), ex.Message));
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
          ShowError(string.Format(_currentCulture, GetText("StatusNetworkError"), ex.Message));
        }
      }
      catch (TaskCanceledException)
      {
        if (selectedPair == _selectedPair)
        {
          ShowError(GetText("StatusTimeout"));
        }
      }
      catch (JsonException ex)
      {
        if (selectedPair == _selectedPair)
        {
          ShowError(string.Format(_currentCulture, GetText("StatusInvalidResponse"), ex.Message));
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
        if (_refreshPending && !_isLoadingHistory && !_lifetimeCancellation.IsCancellationRequested)
        {
          _refreshPending = false;
          _ = RefreshPriceAsync();
        }
      }
    }

    private async Task LoadHistoryAsync(TradingPair pair)
    {
      _historyLoadCancellation?.Cancel();
      var cancellation = new CancellationTokenSource();
      _historyLoadCancellation = cancellation;
      _isLoadingHistory = true;

      try
      {
        var loadedHistory = await ReadHistoryAsync(pair, cancellation.Token);
        if (pair != _selectedPair)
        {
          return;
        }

        _history.Clear();
        _history.AddRange(loadedHistory);
        if (_history.Count > 0)
        {
          PriceText.Text = _history[^1].Price.ToString("N2", _currentCulture);
        }
        RenderChart();
      }
      catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
      {
      }
      catch (FileNotFoundException)
      {
      }
      catch (DirectoryNotFoundException)
      {
      }
      catch (IOException ex)
      {
        if (pair == _selectedPair)
        {
          ShowError(string.Format(_currentCulture, GetText("StatusHistoryReadError"), pair.DisplayName, ex.Message));
        }
      }
      catch (UnauthorizedAccessException ex)
      {
        if (pair == _selectedPair)
        {
          ShowError(string.Format(_currentCulture, GetText("StatusHistoryAccessError"), pair.DisplayName, ex.Message));
        }
      }
      catch (JsonException)
      {
        if (pair == _selectedPair)
        {
          ShowError(string.Format(_currentCulture, GetText("StatusHistoryInvalid"), pair.DisplayName));
        }
      }
      catch (InvalidDataException)
      {
        if (pair == _selectedPair)
        {
          ShowError(string.Format(_currentCulture, GetText("StatusHistoryInvalid"), pair.DisplayName));
        }
      }
      finally
      {
        if (ReferenceEquals(_historyLoadCancellation, cancellation))
        {
          _historyLoadCancellation = null;
          _isLoadingHistory = false;
          if (_refreshPending && !_lifetimeCancellation.IsCancellationRequested)
          {
            _refreshPending = false;
            _ = RefreshPriceAsync();
          }
        }
        cancellation.Dispose();
      }
    }

    private async Task<List<PricePoint>> ReadHistoryAsync(TradingPair pair, CancellationToken cancellationToken)
    {
      var filePath = System.IO.Path.Combine(AppContext.BaseDirectory, $"{pair.ProductId}.jsonl");
      await _historyFileSemaphore.WaitAsync(cancellationToken);
      try
      {
        await using var stream = new FileStream(
          filePath,
          FileMode.Open,
          FileAccess.Read,
          FileShare.Read,
          4096,
          FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var reader = new StreamReader(stream);
        var history = new List<PricePoint>(CompactHistoryThreshold);
        string? line;
        while ((line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false)) is not null)
        {
          if (string.IsNullOrWhiteSpace(line))
          {
            continue;
          }

          var record = JsonSerializer.Deserialize<SavedPriceRecord>(line);
          if (record is null ||
              record.Timestamp == default ||
              record.ProductId != pair.ProductId ||
              record.Currency != pair.Currency ||
              record.Price <= 0)
          {
            throw new InvalidDataException();
          }

          AddHistoryPoint(history, new PricePoint(record.Timestamp, record.Price));
        }

        return history;
      }
      finally
      {
        _historyFileSemaphore.Release();
      }
    }

    private static void AddHistoryPoint(List<PricePoint> history, PricePoint point)
    {
      history.Add(point);
      if (history.Count <= CompactHistoryThreshold)
      {
        return;
      }

      var compacted = new List<PricePoint>((history.Count + 1) / 2);
      for (var i = 0; i + 1 < history.Count; i += 2)
      {
        var first = history[i];
        var second = history[i + 1];
        var sampleCount = first.SampleCount + second.SampleCount;
        var elapsedTicks = (decimal)(second.Timestamp - first.Timestamp).Ticks * second.SampleCount / sampleCount;
        var timestamp = first.Timestamp + TimeSpan.FromTicks((long)elapsedTicks);
        var price = (first.Price * first.SampleCount + second.Price * second.SampleCount) / sampleCount;
        compacted.Add(new PricePoint(timestamp, price, sampleCount));
      }

      if (history.Count % 2 == 1)
      {
        compacted.Add(history[^1]);
      }

      history.Clear();
      history.AddRange(compacted);
    }

    private async Task SavePriceAsync(
      TradingPair pair,
      PricePoint point,
      CancellationToken cancellationToken)
    {
      var filePath = System.IO.Path.Combine(AppContext.BaseDirectory, $"{pair.ProductId}.jsonl");
      var record = new SavedPriceRecord(point.Timestamp, pair.ProductId, pair.Currency, point.Price);
      var jsonLine = JsonSerializer.Serialize(record) + Environment.NewLine;
      await _historyFileSemaphore.WaitAsync(cancellationToken);
      try
      {
        await File.AppendAllTextAsync(filePath, jsonLine, cancellationToken);
      }
      finally
      {
        _historyFileSemaphore.Release();
      }
    }

    private AppSettings LoadSettings()
    {
      var defaultSettings = new AppSettings(TradingPairs[0].ProductId, 60, "fr-FR");
      try
      {
        var json = File.ReadAllText(GetSettingsFilePath());
        var settings = JsonSerializer.Deserialize<AppSettings>(json);
        if (settings is not null &&
            settings.ProductId is not null &&
            TradingPairs.Any(pair => pair.ProductId == settings.ProductId) &&
            RefreshIntervals.Contains(settings.RefreshIntervalSeconds))
        {
          if (settings.Language is null)
          {
            return settings with { Language = defaultSettings.Language };
          }

          if (Languages.Any(language => language.CultureName == settings.Language))
          {
            return settings;
          }

          _settingsLoadErrorKey = "StatusSettingsInvalid";
          return settings with { Language = defaultSettings.Language };
        }

        _settingsLoadErrorKey = "StatusSettingsInvalid";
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
        _settingsLoadErrorKey = "StatusSettingsReadError";
        _settingsLoadErrorDetail = ex.Message;
      }
      catch (UnauthorizedAccessException ex)
      {
        _settingsLoadErrorKey = "StatusSettingsAccessError";
        _settingsLoadErrorDetail = ex.Message;
      }
      catch (JsonException ex)
      {
        _settingsLoadErrorKey = "StatusSettingsFileInvalid";
        _settingsLoadErrorDetail = ex.Message;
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

      var settings = new AppSettings(_selectedPair.ProductId, intervalSeconds, _selectedLanguage.CultureName);
      var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
      try
      {
        File.WriteAllText(GetSettingsFilePath(), json);
        _settingsLoadErrorKey = null;
        _settingsLoadErrorDetail = null;
      }
      catch (IOException ex)
      {
        ShowError(string.Format(_currentCulture, GetText("StatusSettingsSaveError"), ex.Message));
      }
      catch (UnauthorizedAccessException ex)
      {
        ShowError(string.Format(_currentCulture, GetText("StatusSettingsAccessError"), ex.Message));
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
        AddText(GetText("ChartPlaceholder"),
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
        AddText($"{price.ToString("N0", _currentCulture)} {_selectedPair.Symbol}", 0, y - 9, left - 10,
          HorizontalAlignment.Right, Color.FromRgb(148, 163, 184));
      }

      var points = new PointCollection();
      var firstTimestamp = _history[0].Timestamp;
      var timeRangeTicks = (_history[^1].Timestamp - firstTimestamp).Ticks;
      for (var i = 0; i < _history.Count; i++)
      {
        var x = timeRangeTicks <= 0
          ? left + plotWidth * i / Math.Max(_history.Count - 1, 1)
          : left + plotWidth * (_history[i].Timestamp - firstTimestamp).Ticks / timeRangeTicks;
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

      AddText(_history[0].Timestamp.ToString("t", _currentCulture),
        left, height - bottom + 8, 60, HorizontalAlignment.Left, Color.FromRgb(148, 163, 184));
      AddText(_history[^1].Timestamp.ToString("t", _currentCulture),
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

    private sealed record PricePoint(DateTimeOffset Timestamp, decimal Price, long SampleCount = 1);

    private sealed record SavedPriceRecord(DateTimeOffset Timestamp, string ProductId, string Currency, decimal Price);

    private sealed record TradingPair(string DisplayName, string ProductId, string TitleResourceKey, string Symbol, string Currency);

    private sealed record LanguageOption(string DisplayName, string CultureName);

    private sealed record AppSettings(string? ProductId, int RefreshIntervalSeconds, string? Language);
  }
}

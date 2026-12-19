using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace MusicManager;

public partial class ConversionWindow : Window
{
    private readonly Mp3Conversion converter;
    private readonly CancellationTokenSource cancellation;
    private readonly ConversionJob[] jobs;
    private readonly int workerCount;
    private readonly Stopwatch elapsed = new();
    private readonly DispatcherTimer timer;
    private bool finished;

    internal ConversionWindow(Window owner, Mp3Conversion converter, string[] files, int workers, CancellationTokenSource cancellation)
    {
        InitializeComponent();
        Owner = owner;
        WindowChromeService.Attach(this, Frame);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        this.converter = converter;
        this.cancellation = cancellation;
        jobs = files.Select(path => new ConversionJob(path)).ToArray();
        workerCount = Math.Min(workers, jobs.Length);
        JobsList.ItemsSource = jobs;
        WorkersText.Text = workerCount == 1 ? "1 encoder" : $"{workerCount:N0} parallel encoders";
        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        timer.Tick += (_, _) => UpdateProgress();
        ContentRendered += ConvertFiles;
        Closing += CancelOnClose;
        UpdateProgress();
    }

    internal Mp3Result[] Results => jobs.Select(job => job.Result).Where(result => result != null).ToArray();

    private async void ConvertFiles(object sender, EventArgs args)
    {
        ContentRendered -= ConvertFiles;
        elapsed.Start();
        timer.Start();
        int next = -1;
        CancellationToken token = cancellation.Token;

        async Task EncodeNextAsync()
        {
            while (!token.IsCancellationRequested)
            {
                int index = Interlocked.Increment(ref next);
                if (index >= jobs.Length) break;
                ConversionJob job = jobs[index];
                job.Active = true;
                try
                {
                    job.Result = await converter.ConvertAsync(job.Path, value => job.Fraction = (float)value, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                finally { job.Active = false; }
            }
        }

        try
        {
            await Task.WhenAll(Enumerable.Range(0, workerCount).Select(_ => Task.Run(EncodeNextAsync)));
        }
        finally
        {
            timer.Stop();
            UpdateProgress();
            finished = true;
            Close();
        }
    }

    private void UpdateProgress()
    {
        int completed = jobs.Count(job => job.Result != null);
        double fraction = jobs.Average(job => job.Result != null ? 1 : job.Fraction);
        OverallProgress.Value = fraction;
        SummaryText.Text = cancellation.IsCancellationRequested ? "Canceling…" : $"{completed:N0} of {jobs.Length:N0} processed";
        ElapsedText.Text = $"{elapsed.Elapsed:hh\\:mm\\:ss} elapsed";
        RemainingText.Text = fraction > 0.01 && fraction < 1 && !cancellation.IsCancellationRequested
            ? $"{TimeSpan.FromSeconds(elapsed.Elapsed.TotalSeconds / fraction * (1 - fraction)):hh\\:mm\\:ss} remaining" : "";
        foreach (ConversionJob job in jobs) job.Refresh();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => CancelConversion();

    private void Close_Click(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);

    private void Maximize_Click(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    private void CancelOnClose(object sender, CancelEventArgs e)
    {
        if (finished) return;
        e.Cancel = true;
        CancelConversion();
    }

    private void CancelConversion()
    {
        CancelConversionButton.IsEnabled = false;
        cancellation.Cancel();
        UpdateProgress();
    }

    private sealed class ConversionJob(string path) : INotifyPropertyChanged
    {
        public readonly string Path = path;
        public volatile bool Active;
        public volatile float Fraction;
        public volatile Mp3Result Result;
        public string FileName => System.IO.Path.GetFileName(Path);
        public string Status => Result is Mp3Result result
            ? result.Issue == null ? "Converted" : "Issue"
            : Active ? (Fraction >= 0.9 ? "Verifying" : "Encoding") : "Queued";
        public double Progress => Result is { Issue: null } ? 1 : Fraction;
        public event PropertyChangedEventHandler PropertyChanged;
        private string displayedStatus;
        private double displayedProgress;

        public void Refresh()
        {
            string status = Status;
            double progress = Progress;
            if (status != displayedStatus)
            {
                displayedStatus = status;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
            }
            if (progress != displayedProgress)
            {
                displayedProgress = progress;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Progress)));
            }
        }
    }
}

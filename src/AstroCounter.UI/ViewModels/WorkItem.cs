namespace AstroCounter.UI.ViewModels;

using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Input;

/// <summary>
/// Work that may take long, as it is shown over the page. It appears only when the work is not done at once, and stays a
/// moment between two parts of it, so that nothing flickers.
/// </summary>
public sealed class WorkItem(ICommand? showCommand = null) : INotifyPropertyChanged
{
    private static readonly TimeSpan AppearsAfter = TimeSpan.FromMilliseconds(300), Lingers = TimeSpan.FromMilliseconds(600);

    private readonly Stopwatch _running = new(), _resting = new();
    private string _title = "", _detail = "", _showText = "", _elapsedText = "";
    private double _percent = -1;
    private bool _isShown, _isWorking, _isTurkish = true;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Title { get => _title; private set => Set(ref _title, value, nameof(Title)); }
    public string Detail { get => _detail; private set => Set(ref _detail, value, nameof(Detail)); }
    public string ElapsedText { get => _elapsedText; private set => Set(ref _elapsedText, value, nameof(ElapsedText)); }
    public string ShowText { get => _showText; set => Set(ref _showText, value, nameof(ShowText)); }
    public bool CanShow => showCommand != null;
    public ICommand? ShowCommand => showCommand;
    public bool IsShown
    {
        get => _isShown;
        private set
        {
            if (Set(ref _isShown, value, nameof(IsShown))) Raise(nameof(IsAway));
        }
    }

    public bool IsAway => !_isShown;
    /// <summary>Below zero while it is not known.</summary>
    public double Percent
    {
        get => _percent;
        private set
        {
            if (!Set(ref _percent, value, nameof(Percent))) return;
            Raise(nameof(BarValue));
            Raise(nameof(PercentText));
        }
    }

    public double BarValue => Math.Max(0, _percent);
    public string PercentText => _percent < 0 ? "" : _isTurkish ? $"%{_percent:0}" : $"{_percent:0}%";
    /// <summary>Nothing runs, and nothing is shown any more.</summary>
    public bool IsOver => !_isWorking && !_isShown;

    /// <summary>Takes over how the work stands. Called when something changed, and regularly while it runs.</summary>
    /// <param name="isHidden">The page itself already shows this work large.</param>
    public void Update(bool isWorking, string title, string detail, double percent, bool isTurkish, bool isHidden = false)
    {
        if (_isTurkish != isTurkish)
        {
            _isTurkish = isTurkish;
            Raise(nameof(PercentText));
        }

        if (isWorking)
        {
            if (!_isWorking)
            {
                if (!_isShown) _running.Restart();
                _resting.Reset();
            }

            // The amount never runs backwards within one part of the work.
            bool samePart = _isWorking && title == _title;
            Percent = percent <= 0.01 && !samePart ? -1 : samePart ? Math.Max(_percent, percent <= 0.01 ? -1 : percent) : percent;
            if (title.Length > 0) Title = title;
            Detail = detail == title ? "" : detail;
        }
        else if (_isWorking)
        {
            _resting.Restart();
        }

        _isWorking = isWorking;
        int seconds = (int)_running.Elapsed.TotalSeconds;
        ElapsedText = seconds < 60
            ? $"{seconds} {(isTurkish ? "sn" : "s")}"
            : $"{seconds / 60} {(isTurkish ? "dk" : "min")} {seconds % 60} {(isTurkish ? "sn" : "s")}";
        IsShown = !isHidden && (isWorking ? _isShown || _running.Elapsed >= AppearsAfter : _isShown && _resting.Elapsed < Lingers);
    }

    private bool Set<T>(ref T field, T value, string name)
    {
        if (Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }

    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

namespace AstroCounter.UI.ViewModels;

using System;
using System.Windows.Input;
using AstroCounter.Core.Library;

/// <summary>Small things for the fun of it: shooting stars to catch while waiting, days to remember, and hidden words.</summary>
public partial class MainViewModel
{
    private int _caught, _bestCatch, _logoClicks;
    private DateTime _lastLogoClick;
    private string _typed = "";
    private bool _isPlaying;
    private ICommand? _caughtCommand, _logoCommand, _stopPlayingCommand;

    /// <summary>Given the number caught in this round.</summary>
    public ICommand CaughtCommand => _caughtCommand ??= new RelayCommand(p =>
    {
        _caught = (int)p!;
        _bestCatch = Math.Max(_bestCatch, _caught);
        if (_caught >= Logbook.CatchGoal) Reach(Logbook.Catcher);
        OnPropertyChanged(nameof(CatchText));
    });

    public bool CanPlay => Motion.IsOn;
    public string CatchText => _caught == 0
        ? IsTurkish ? "Beklerken kayan yıldızlara tıklayın." : "Click the shooting stars while you wait."
        : (IsTurkish ? $"{_caught} kayan yıldız yakaladınız" : $"You caught {_caught} shooting star{(_caught == 1 ? "" : "s")}")
            + (_bestCatch > _caught ? IsTurkish ? $", en iyisi {_bestCatch}" : $", your best is {_bestCatch}" : "");

    /// <summary>The hidden night of shooting stars.</summary>
    public bool IsPlaying { get => _isPlaying; private set => SetProperty(ref _isPlaying, value); }
    public string L_PlayTitle => IsTurkish ? "Göktaşı yağmuru" : "Meteor shower";
    public string L_StopPlaying => IsTurkish ? "Uygulamaya dön" : "Back to the app";
    public ICommand StopPlayingCommand => _stopPlayingCommand ??= new RelayCommand(() => IsPlaying = false, () => IsPlaying);

    /// <summary>One click for each of the Seven Sisters.</summary>
    public ICommand LogoCommand => _logoCommand ??= new RelayCommand(() =>
    {
        var now = DateTime.UtcNow;
        _logoClicks = now - _lastLogoClick < TimeSpan.FromSeconds(1.2) ? _logoClicks + 1 : 1;
        _lastLogoClick = now;
        if (_logoClicks < 7) return;
        _logoClicks = 0;
        Reach(Logbook.Curious);
        IsPlaying = CanPlay;
        CommandManager.InvalidateRequerySuggested();
    });

    /// <summary>Letters typed beside any text box.</summary>
    internal void OnTyped(string text)
    {
        _typed = (_typed + text.ToLowerInvariant())[^Math.Min(_typed.Length + text.Length, 8)..];
        string? answer =
            _typed.EndsWith("wow", StringComparison.Ordinal) ? IsTurkish
                ? "6EQUJ5. 15 Ağustos 1977'de gelen Wow! sinyalinin kaynağı bugün de bilinmiyor."
                : "6EQUJ5. Where the Wow! signal of 15 August 1977 came from is still not known."
            : _typed.EndsWith("pluto", StringComparison.Ordinal) ? IsTurkish
                ? "Plüton 2006'dan beri cüce gezegen. Kalbimizdeki yeri değişmedi; üstünde de kocaman bir kalp var."
                : "Pluto has been a dwarf planet since 2006. It still has a place in our hearts, and a huge heart on its surface."
            : null;
        if (answer == null) return;
        _typed = "";
        Show(new Notice(answer, "\uE735", seconds: 12));
        Reach(Logbook.Curious);
    }

    /// <summary>What is special about the sky today; empty on most days.</summary>
    public string TodayText => TextFor(DateTime.Now);
    public bool HasToday => TodayText.Length > 0;

    internal string TextFor(DateTime day)
    {
        string Rain(string tr, string en) => IsTurkish
            ? $"Bu gece {tr} göktaşı yağmuru en yoğun zamanlarında. Geniş açıyla, uzun pozla deneyin."
            : $"The {en} meteor shower is near its peak tonight. Try a wide lens and long exposures.";
        return (day.Month, day.Day) switch
        {
            (1, 3 or 4) => Rain("Quadrantid", "Quadrantid"),
            (4, 21 or 22 or 23) => Rain("Lirid", "Lyrid"),
            (5, 5 or 6) => Rain("Eta Akuarid", "Eta Aquariid"),
            (8, 11 or 12 or 13) => Rain("Perseid", "Perseid"),
            (10, 21 or 22) => Rain("Orionid", "Orionid"),
            (11, 17 or 18) => Rain("Leonid", "Leonid"),
            (12, 13 or 14) => Rain("Geminid", "Geminid"),
            (12, 21 or 22 or 23) => Rain("Ursid", "Ursid"),
            (1, 7) => IsTurkish ? "1610'da bugün Galileo, Jüpiter'in uydularını ilk kez gördü." : "On this day in 1610 Galileo first saw the moons of Jupiter.",
            (3, 22) => IsTurkish ? "Bugün Uluğ Bey'in doğum günü. 1.018 yıldızı Semerkant'ta ölçtürdü." : "Today is the birthday of Ulugh Beg, whose observatory in Samarkand measured 1,018 stars.",
            (4, 12) => IsTurkish ? "1961'de bugün Yuri Gagarin uzaya çıkan ilk insan oldu." : "On this day in 1961 Yuri Gagarin became the first human in space.",
            (4, 24) => IsTurkish ? "Hubble Uzay Teleskobu 1990'da bugün fırlatıldı." : "The Hubble Space Telescope was launched on this day in 1990.",
            (7, 20) => IsTurkish ? "1969'da bugün insanlar ilk kez Ay'a indi." : "On this day in 1969 humans first landed on the Moon.",
            (12, 25) => IsTurkish ? "James Webb Uzay Teleskobu 2021'de bugün fırlatıldı." : "The James Webb Space Telescope was launched on this day in 2021.",
            _ => "",
        };
    }
}

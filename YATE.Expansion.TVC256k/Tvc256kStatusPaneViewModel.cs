using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using YATE.Core.Emulation.Chips;

namespace YATE.Expansion.TVC256k;

public sealed class Tvc256kStatusPaneViewModel : INotifyPropertyChanged
{
    private const int VoiceCount = 3;
    private const int SpriteCount = 16;
    private const int SpritePixelWidth = 24;
    private const int SpritePixelHeight = 21;
    private const double SidClock = 985337.0;
    private const double AccumulatorRange = 16777216.0; // 2^24

    private int _selectedVoice;
    private int _selectedSprite;

    private string _activeDrive = "-";
    private string _memoryU2 = "-";
    private string _memoryU3 = "-";
    private string _romBank = "-";
    private string _volume = "-";
    private string _voice3Off = "-";

    private string _voiceLabel = "1";
    private string _voiceFrequency = "0000";
    private string _voiceFrequencyHz = "n/a";
    private string _voicePulseWidth = "000";
    private string _voiceWaveform = "-";
    private string _voiceGate = "off";
    private string _voiceAdsr = "0/0/0/0";
    private string _voiceEnvelope = "00";
    private string _voiceEnvelopeState = "-";

    private string _voice1Summary = "-";
    private string _voice2Summary = "-";
    private string _voice3Summary = "-";

    private short[] _waveformSamples = [];

    private string _spriteLabel = "0";
    private string _spriteEnabled = "-";
    private string _spritePosition = "-";
    private string _spritePhase = "-";
    private string _spriteMode = "-";
    private string _spriteColor = "-";
    private string _spriteLayer = "-";
    private WriteableBitmap? _spriteImage;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string ActiveDrive { get => _activeDrive; private set => SetProperty(ref _activeDrive, value); }
    public string MemoryU2 { get => _memoryU2; private set => SetProperty(ref _memoryU2, value); }
    public string MemoryU3 { get => _memoryU3; private set => SetProperty(ref _memoryU3, value); }
    public string RomBank { get => _romBank; private set => SetProperty(ref _romBank, value); }
    public string Volume { get => _volume; private set => SetProperty(ref _volume, value); }
    public string Voice3Off { get => _voice3Off; private set => SetProperty(ref _voice3Off, value); }

    public string VoiceLabel { get => _voiceLabel; private set => SetProperty(ref _voiceLabel, value); }
    public string VoiceFrequency { get => _voiceFrequency; private set => SetProperty(ref _voiceFrequency, value); }
    public string VoiceFrequencyHz { get => _voiceFrequencyHz; private set => SetProperty(ref _voiceFrequencyHz, value); }
    public string VoicePulseWidth { get => _voicePulseWidth; private set => SetProperty(ref _voicePulseWidth, value); }
    public string VoiceWaveform { get => _voiceWaveform; private set => SetProperty(ref _voiceWaveform, value); }
    public string VoiceGate { get => _voiceGate; private set => SetProperty(ref _voiceGate, value); }
    public string VoiceAdsr { get => _voiceAdsr; private set => SetProperty(ref _voiceAdsr, value); }
    public string VoiceEnvelope { get => _voiceEnvelope; private set => SetProperty(ref _voiceEnvelope, value); }
    public string VoiceEnvelopeState { get => _voiceEnvelopeState; private set => SetProperty(ref _voiceEnvelopeState, value); }

    public string Voice1Summary { get => _voice1Summary; private set => SetProperty(ref _voice1Summary, value); }
    public string Voice2Summary { get => _voice2Summary; private set => SetProperty(ref _voice2Summary, value); }
    public string Voice3Summary { get => _voice3Summary; private set => SetProperty(ref _voice3Summary, value); }

    public short[] WaveformSamples { get => _waveformSamples; private set => SetProperty(ref _waveformSamples, value); }

    public string SpriteLabel { get => _spriteLabel; private set => SetProperty(ref _spriteLabel, value); }
    public string SpriteEnabled { get => _spriteEnabled; private set => SetProperty(ref _spriteEnabled, value); }
    public string SpritePosition { get => _spritePosition; private set => SetProperty(ref _spritePosition, value); }
    public string SpritePhase { get => _spritePhase; private set => SetProperty(ref _spritePhase, value); }
    public string SpriteMode { get => _spriteMode; private set => SetProperty(ref _spriteMode, value); }
    public string SpriteColor { get => _spriteColor; private set => SetProperty(ref _spriteColor, value); }
    public string SpriteLayer { get => _spriteLayer; private set => SetProperty(ref _spriteLayer, value); }
    public WriteableBitmap? SpriteImage { get => _spriteImage; private set => SetProperty(ref _spriteImage, value); }

    public void SelectPreviousVoice()
    {
        _selectedVoice = (_selectedVoice + VoiceCount - 1) % VoiceCount;
        Refresh();
    }

    public void SelectNextVoice()
    {
        _selectedVoice = (_selectedVoice + 1) % VoiceCount;
        Refresh();
    }

    public void SelectPreviousSprite()
    {
        _selectedSprite = (_selectedSprite + SpriteCount - 1) % SpriteCount;
        Refresh();
    }

    public void SelectNextSprite()
    {
        _selectedSprite = (_selectedSprite + 1) % SpriteCount;
        Refresh();
    }

    public void Refresh()
    {
        Tvc256kStatusSnapshot? snapshot = Tvc256kStatusStore.CreateSnapshot();
        if (snapshot is null)
        {
            ActiveDrive = MemoryU2 = MemoryU3 = RomBank = Volume = Voice3Off = "-";
            Voice1Summary = Voice2Summary = Voice3Summary = "(card not running)";
            WaveformSamples = [];
            SpriteEnabled = SpritePosition = SpritePhase = SpriteMode = SpriteColor = SpriteLayer = "-";
            SpriteImage = null;
            return;
        }

        ActiveDrive = snapshot.ActiveDrive;
        MemoryU2 = snapshot.MemoryU2;
        MemoryU3 = snapshot.MemoryU3;
        RomBank = snapshot.RomBank.ToString(CultureInfo.InvariantCulture);

        SidDebugSnapshot sid = snapshot.Sid;
        Volume = $"{sid.Volume}/15";
        Voice3Off = sid.Voice3Off ? "yes" : "no";

        Voice1Summary = SummariseVoice(sid.Voices, 0);
        Voice2Summary = SummariseVoice(sid.Voices, 1);
        Voice3Summary = SummariseVoice(sid.Voices, 2);

        ApplySelectedVoice(sid.Voices);
        WaveformSamples = snapshot.WaveformSamples;

        ApplySelectedSprite(snapshot.Sprites);
    }

    private void ApplySelectedSprite(IReadOnlyList<Tvc256kSpriteSnapshot> sprites)
    {
        SpriteLabel = _selectedSprite.ToString(CultureInfo.InvariantCulture);
        if (sprites.Count <= _selectedSprite)
        {
            return;
        }

        Tvc256kSpriteSnapshot sprite = sprites[_selectedSprite];
        SpriteEnabled = sprite.Enabled ? "yes" : "no";
        SpritePosition = $"{sprite.X}, {sprite.Y}";
        SpritePhase = sprite.Phase.ToString(CultureInfo.InvariantCulture);
        SpriteMode = sprite.SixteenColor ? "16 colour" : "2 colour";
        SpriteColor = sprite.SixteenColor ? "(in image)" : sprite.Color.ToString(CultureInfo.InvariantCulture);
        SpriteLayer = sprite.Foreground ? "foreground" : "background";
        SpriteImage = BuildSpriteBitmap(sprite.Image);
    }

    private static WriteableBitmap? BuildSpriteBitmap(int[] pixels)
    {
        if (pixels.Length < SpritePixelWidth * SpritePixelHeight)
        {
            return null;
        }

        var bitmap = new WriteableBitmap(
            new PixelSize(SpritePixelWidth, SpritePixelHeight),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Unpremul);

        using (ILockedFramebuffer framebuffer = bitmap.Lock())
        {
            Marshal.Copy(pixels, 0, framebuffer.Address, SpritePixelWidth * SpritePixelHeight);
        }

        return bitmap;
    }

    private void ApplySelectedVoice(SidVoiceSnapshot[] voices)
    {
        VoiceLabel = (_selectedVoice + 1).ToString(CultureInfo.InvariantCulture);
        if (voices.Length <= _selectedVoice)
        {
            return;
        }

        SidVoiceSnapshot voice = voices[_selectedVoice];
        VoiceFrequency = voice.Frequency.ToString("X4");
        VoiceFrequencyHz = FormatFrequency(voice.Frequency);
        VoicePulseWidth = voice.PulseWidth.ToString("X3");
        VoiceWaveform = DescribeWaveform(voice.Control);
        VoiceGate = (voice.Control & 0x01) != 0 ? "on" : "off";
        VoiceAdsr = $"{voice.Attack}/{voice.Decay}/{voice.Sustain}/{voice.Release}";
        VoiceEnvelope = voice.Envelope.ToString("X2");
        VoiceEnvelopeState = voice.EnvelopeState;
    }

    private static string SummariseVoice(SidVoiceSnapshot[] voices, int index)
    {
        if (voices.Length <= index)
        {
            return "-";
        }

        SidVoiceSnapshot voice = voices[index];
        return $"{DescribeWaveform(voice.Control),-11} env {voice.Envelope:X2}";
    }

    private static string FormatFrequency(ushort frequency)
    {
        if (frequency == 0)
        {
            return "n/a";
        }

        double hz = frequency * SidClock / AccumulatorRange;
        return $"{hz:0.0} Hz";
    }

    private static string DescribeWaveform(byte control)
    {
        var parts = new List<string>(4);
        if ((control & 0x10) != 0) parts.Add("tri");
        if ((control & 0x20) != 0) parts.Add("saw");
        if ((control & 0x40) != 0) parts.Add("pulse");
        if ((control & 0x80) != 0) parts.Add("noise");

        string waveform = parts.Count == 0 ? "-" : string.Join("+", parts);
        if ((control & 0x04) != 0) waveform += " ring";
        if ((control & 0x02) != 0) waveform += " sync";
        if ((control & 0x08) != 0) waveform += " test";
        return waveform;
    }

    private void SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

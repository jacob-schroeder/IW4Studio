namespace IW4.Studio.Desktop.Editors;

internal interface IPreviewPlayback
{
    bool CanPlay { get; }
    bool CanRestart { get; }
    bool IsPlaying { get; }
    string PlayPauseToolTip { get; }
    void TogglePlayback();
    void RestartPlayback();
}

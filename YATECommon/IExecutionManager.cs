namespace YATECommon
{
  public interface IExecutionManager
  {
    void Initialize(IAudioManager in_audio_manager);

    ITVComputer ITVC { get; }
  }
}

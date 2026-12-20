namespace QuantumCore.API;

public enum WhisperType : byte
{
    CHAT = 0,
    UNKNOWN_RECIPIENT = 1,
    ERROR = 4 // the original's WHISPER_TYPE_ERROR: the message is shown as an error from the target
}
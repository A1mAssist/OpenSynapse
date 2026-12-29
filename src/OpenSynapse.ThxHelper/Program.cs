using System.Text;
using System.Text.Json;
using OpenSynapse.Windows.Audio;

if (PackSdkCommand.TryRun(args) is int code)
{
    Environment.ExitCode = code;
    return;
}

using var output = ThxHelperProtocolOutput.Open();
ThxAudioHelperSession? laptopSession = null;
ThxHeadsetHelperSession? headsetSession = null;
using var microphoneSession = new SeirenMiniHelperSession();
using var input = new StreamReader(
    Console.OpenStandardInput(),
    new UTF8Encoding(false, true),
    detectEncodingFromByteOrderMarks: false,
    bufferSize: 4096,
    leaveOpen: false);

while (input.ReadLine() is { } line)
{
    ThxAudioHelperResponse response;
    try
    {
        var request = JsonSerializer.Deserialize<ThxAudioHelperRequest>(line)
            ?? throw new InvalidDataException("THX helper request is empty.");
        if (request.NativeVersion == "seiren-mini")
        {
            response = microphoneSession.Execute(request);
        }
        else if (request.NativeVersion is null)
        {
            laptopSession ??= new ThxAudioHelperSession();
            response = laptopSession.Execute(request);
        }
        else
        {
            headsetSession ??= new ThxHeadsetHelperSession();
            response = headsetSession.Execute(request);
        }
    }
    catch (Exception)
    {
        response = new ThxAudioHelperResponse(
            ThxAudioHelperProtocol.Version,
            false,
            null,
            "ThxHelperFailed");
    }

    output.WriteLine(
        ThxAudioHelperProtocol.ResponsePrefix + JsonSerializer.Serialize(response));
}

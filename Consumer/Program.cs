if (args is [var healthMap, "--verify-decoder"])
{
    DecodeTests.Run(new Decoder(healthMap));
    return 0;
}
if (args is [var portableMap, "--portable", var portablePipe, var stopName])
    return await MirrorTrial.Run(new Decoder(portableMap), null, portablePipe, stopName);
if (args is [var liveMap, "--phoenix-mirror", var liveOutput, "--live-pipe", var pipeName])
    return await MirrorTrial.Run(new Decoder(liveMap), liveOutput, pipeName);
if (args is [var map, "--phoenix-mirror", var output])
    return await MirrorTrial.Run(new Decoder(map), output);
if (args.Length is < 1 or > 2) return 2;
var decoder = new Decoder(args[0]);
DecodeTests.Run(decoder);
await ExportTests.Run(decoder, args.Length == 2 ? args[1] : null);
await MirrorTests.Run(decoder);
await LivePipeTests.Run(decoder);
return 0;

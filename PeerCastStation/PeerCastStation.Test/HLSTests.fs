module HLSTests

open System
open System.Collections.Generic
open System.Threading
open System.Threading.Tasks
open Xunit
open PeerCastStation.Core
open PeerCastStation.FLV
open PeerCastStation.HTTP

type private TSPacketCapture() =
    let packets = ResizeArray<byte>()
    member _.ToArray() = packets.ToArray()
    interface FLVToMPEG2TS.IMPEG2TSContentSink with
        member _.OnPAT(_) = ()
        member _.OnPMT(_) = ()
        member _.OnTSPackets(bytes) = packets.AddRange(bytes.ToArray())

let private makeVideoTransportStream () =
    let capture = TSPacketCapture()
    let writer = FLVToMPEG2TS.TSWriter(capture)
    let payload = Array.zeroCreate<byte> 300
    payload.[2] <- 1uy
    payload.[3] <- 0xE0uy
    let writeFrame milliseconds keyframe =
        let pcr = FLVToMPEG2TS.TSTimeStamp.FromMilliseconds(milliseconds)
        writer.WriteTSPackets(
            0x100,
            keyframe,
            Nullable(pcr),
            ReadOnlySpan<byte>(payload)
        )
    writeFrame 0L true
    writeFrame 1000L false
    writeFrame 2100L false
    writeFrame 3000L false
    writeFrame 4200L false
    writeFrame 5000L false
    writeFrame 6300L false
    writeFrame 7000L false
    writeFrame 8300L true
    writeFrame 9000L false
    writeFrame 10400L false
    capture.ToArray()

let private createSegmenter () =
    let segmenterType =
        typeof<TSPacket>.Assembly.GetType(
            "PeerCastStation.HTTP.HTTPLiveStreamingSegmenter",
            true
        )
    let instance = Activator.CreateInstance(segmenterType, true)
    segmenterType, instance, instance :?> IContentSink

let private invokeSegments
    (methodName: string)
    (segmenterType: Type)
    (instance: obj)
    (arguments: obj array)
    =
    let methodInfo = segmenterType.GetMethod(methodName)
    let task =
        methodInfo.Invoke(instance, arguments)
        :?> Task<IList<HLSSegment>>
    task.GetAwaiter().GetResult()

[<Fact>]
let ``HLS segmenter publishes approximately two second segments within a long GOP`` () =
    let segmenterType, instance, sink = createSegmenter()
    sink.OnContentHeader(
        Content(
            0,
            TimeSpan.Zero,
            0L,
            ReadOnlyMemory<byte>.Empty,
            PCPChanPacketContinuation.None
        )
    )
    sink.OnContent(
        Content(
            0,
            TimeSpan.Zero,
            0L,
            ReadOnlyMemory<byte>(makeVideoTransportStream()),
            PCPChanPacketContinuation.None
        )
    )
    let segments =
        invokeSegments
            "GetSegmentsAsync"
            segmenterType
            instance
            [| box CancellationToken.None |]
    Assert.Equal(5, segments.Count)
    for segment in segments do
        Assert.InRange(segment.Duration, 1.9, 2.2)
    Assert.True(segments.[0].StartsWithKeyFrame)
    Assert.False(segments.[1].StartsWithKeyFrame)
    Assert.True(segments.[4].StartsWithKeyFrame)
    let playlistSegments =
        invokeSegments
            "GetPlaylistSegmentsAsync"
            segmenterType
            instance
            [| null; box CancellationToken.None |]
    Assert.Single(playlistSegments) |> ignore
    Assert.True(playlistSegments.[0].StartsWithKeyFrame)
    let anchoredPlaylistSegments =
        invokeSegments
            "GetPlaylistSegmentsAsync"
            segmenterType
            instance
            [| box (Nullable(segments.[0].Index)); box CancellationToken.None |]
    Assert.Equal(5, anchoredPlaylistSegments.Count)

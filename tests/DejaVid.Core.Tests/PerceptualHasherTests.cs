using DejaVid.Core.Scanning;

namespace DejaVid.Core.Tests;

public class PerceptualHasherTests
{
    private static byte[] MakeGradientFrame()
    {
        var frame = new byte[PerceptualHasher.RawFrameBytes];
        for (var y = 0; y < PerceptualHasher.GridHeight; y++)
        {
            for (var x = 0; x < PerceptualHasher.GridWidth; x++)
            {
                // Distinct asymmetric luminance pattern
                frame[y * PerceptualHasher.GridWidth + x] = (byte)(((x * 23 + y * 17 + (x * y * 3)) % 240) + 10);
            }
        }
        return frame;
    }

    private static byte[] FlipHorizontally(byte[] frame)
    {
        var flipped = new byte[frame.Length];
        for (var y = 0; y < PerceptualHasher.GridHeight; y++)
        {
            for (var x = 0; x < PerceptualHasher.GridWidth; x++)
            {
                flipped[y * PerceptualHasher.GridWidth + x] =
                    frame[y * PerceptualHasher.GridWidth + (PerceptualHasher.GridWidth - 1 - x)];
            }
        }
        return flipped;
    }

    [Fact]
    public void IdenticalFrame_HasZeroHammingDistance()
    {
        var frame = MakeGradientFrame();
        var h1 = PerceptualHasher.ComputeDHash(frame);
        var h2 = PerceptualHasher.ComputeDHash(frame);

        Assert.Equal(0, PerceptualHasher.HammingDistance(h1, h2));
        Assert.Equal(1.0, PerceptualHasher.Similarity(h1, h2));
    }

    [Fact]
    public void HorizontallyFlippedFrame_MatchesMirroredDHashExactly()
    {
        var frame = MakeGradientFrame();
        var flippedFrame = FlipHorizontally(frame);

        var normalOfFlipped = PerceptualHasher.ComputeDHash(flippedFrame);
        var mirroredOfOriginal = PerceptualHasher.ComputeMirroredDHash(frame);

        Assert.Equal(normalOfFlipped, mirroredOfOriginal);
        Assert.Equal(1.0, PerceptualHasher.Similarity(normalOfFlipped, mirroredOfOriginal));
    }

    [Fact]
    public void PackAndUnpack_RoundTripsCleanly()
    {
        ulong[] original = [0x0123456789ABCDEFUL, 0xFEDCBA9876543210UL, 42UL];
        var packed = PerceptualHasher.PackHashes(original);
        var unpacked = PerceptualHasher.UnpackHashes(packed);

        Assert.Equal(original, unpacked);
    }

    [Fact]
    public void CompareSubsequence_DetectsTrimmedClipInsideLongerVideo()
    {
        ulong[] fullVideo = [1, 2, 3, 0xAAAA, 0xBBBB, 0xCCCC, 0xDDDD, 9, 10, 11];
        ulong[] trimmedClip = [0xAAAA, 0xBBBB, 0xCCCC, 0xDDDD];

        var sim = PerceptualHasher.CompareSubsequence(fullVideo, trimmedClip, minOverlapFrames: 3);
        Assert.Equal(1.0, sim);
    }
}

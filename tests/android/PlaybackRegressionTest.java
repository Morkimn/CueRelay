package com.codex.pocketplayer;

import java.io.ByteArrayInputStream;
import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.util.Arrays;

/** Run with java -ea after compiling together with SleepTimer and PcmFrames. */
public final class PlaybackRegressionTest {
    public static void main(String[] args) throws IOException {
        if (!PlaybackRegressionTest.class.desiredAssertionStatus()) throw new IllegalStateException("Use -ea");
        SleepTimer timed = new SleepTimer("pc-a", "one", 5000);
        assert !timed.due(4999, "pc-a", "one");
        assert !timed.due(5000, "pc-b", "two");
        assert timed.due(5000, "pc-a", "two");
        SleepTimer track = new SleepTimer("pc-a", "one", 0);
        assert !track.due(100, "pc-a", "");
        assert !track.due(100, "pc-b", "two");
        assert !track.due(100, "pc-a", "one");
        assert track.due(100, "pc-a", "two");

        byte[] pcm = {1, 2, 3, 4, 5, 6, 7, 8};
        for (int split = 1; split <= pcm.length; split++) {
            final int first = split;
            ByteArrayInputStream input = new ByteArrayInputStream(pcm) {
                @Override public int read(byte[] b, int offset, int len) {
                    return super.read(b, offset, pos == 0 ? first : len);
                }
            };
            ByteArrayOutputStream output = new ByteArrayOutputStream();
            PcmFrames.copy(input, 8, () -> true, (data, offset, count) -> {
                assert count >= 4 && count % 4 == 0;
                output.write(data, offset, 4);
                return 4;
            });
            assert Arrays.equals(pcm, output.toByteArray());
        }
        for (int result : new int[] {0, -6}) {
            try {
                PcmFrames.copy(new ByteArrayInputStream(pcm), 8, () -> true, (b, i, n) -> result);
                throw new AssertionError("Invalid write accepted");
            } catch (IOException expected) {
                assert expected.getMessage().contains("AudioTrack");
            }
        }
        System.out.println("SleepTimer and PcmFrames passed");
    }
}

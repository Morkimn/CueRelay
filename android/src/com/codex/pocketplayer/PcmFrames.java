package com.codex.pocketplayer;

import java.io.IOException;
import java.io.InputStream;
import java.util.function.BooleanSupplier;

final class PcmFrames {
    interface Sink {
        int write(byte[] buffer, int offset, int count);
    }

    // Two 16-bit samples per frame. Network reads can split either sample.
    static void copy(InputStream input, int capacity, BooleanSupplier running, Sink sink) throws IOException {
        byte[] buffer = new byte[capacity + 3];
        int pending = 0;
        while (running.getAsBoolean()) {
            int count = input.read(buffer, pending, capacity);
            if (count < 0) {
                if (pending != 0) throw new IOException("Incomplete PCM frame");
                return;
            }
            int total = pending + count;
            int complete = total - total % 4;
            int offset = 0;
            while (offset < complete && running.getAsBoolean()) {
                int written = sink.write(buffer, offset, complete - offset);
                if (written <= 0 || written % 4 != 0 || written > complete - offset)
                    throw new IOException("AudioTrack write failed: " + written);
                offset += written;
            }
            pending = total - complete;
            System.arraycopy(buffer, complete, buffer, 0, pending);
        }
    }
}

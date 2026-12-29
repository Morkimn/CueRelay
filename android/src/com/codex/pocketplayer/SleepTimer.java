package com.codex.pocketplayer;

/** Immutable timer for one Windows media session. A zero deadline means track change. */
final class SleepTimer {
    final String sourceId;
    final String title;
    final long deadline;

    SleepTimer(String sourceId, String title, long deadline) {
        this.sourceId = sourceId;
        this.title = title;
        this.deadline = deadline;
    }

    boolean atTrackEnd() { return deadline == 0; }

    boolean due(long now, String id, String currentTitle) {
        if (!sourceId.equals(id)) return false;
        if (!atTrackEnd()) return now >= deadline;
        return !currentTitle.isEmpty() && !title.equals(currentTitle);
    }
}

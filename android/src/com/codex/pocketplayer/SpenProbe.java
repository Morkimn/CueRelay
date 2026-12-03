package com.codex.pocketplayer;

import android.app.KeyguardManager;
import android.content.Context;
import android.os.PowerManager;
import android.util.Log;
import android.view.KeyEvent;

final class SpenProbe {
    static final String PREFERENCE = "spen-probe";
    private static volatile boolean activityResumed;

    static boolean enabled(Context context) {
        return BuildProfile.DEV && Pairing.prefs(context).getBoolean(PREFERENCE, false);
    }

    static boolean handleAirAction(Context context, KeyEvent key) {
        if (!enabled(context)) return false;
        String slot;
        switch (key.getKeyCode()) {
            case KeyEvent.KEYCODE_PAGE_UP: slot = "click"; break;
            case KeyEvent.KEYCODE_PAGE_DOWN: slot = "double_click"; break;
            case KeyEvent.KEYCODE_DPAD_LEFT: slot = "swipe_left"; break;
            case KeyEvent.KEYCODE_DPAD_RIGHT: slot = "swipe_right"; break;
            case KeyEvent.KEYCODE_DPAD_UP: slot = "swipe_up"; break;
            case KeyEvent.KEYCODE_DPAD_DOWN: slot = "swipe_down"; break;
            case KeyEvent.KEYCODE_MOVE_HOME: slot = "circle_ccw"; break;
            case KeyEvent.KEYCODE_MOVE_END: slot = "circle_cw"; break;
            case KeyEvent.KEYCODE_UNKNOWN:
                if (key.getAction() == KeyEvent.ACTION_DOWN && key.getRepeatCount() == 0)
                    record(context, "unmapped_key_scan_" + key.getScanCode());
                return false;
            default: return false;
        }
        if (key.getAction() == KeyEvent.ACTION_DOWN && key.getRepeatCount() == 0)
            record(context, "air_slot_" + slot + "_" + KeyEvent.keyCodeToString(key.getKeyCode()));
        return true;
    }

    static void activity(Context context, boolean resumed) {
        activityResumed = resumed;
        if (enabled(context)) record(context, resumed ? "activity_resumed" : "activity_paused");
    }

    static void mediaButton(Context context, KeyEvent key) {
        if (enabled(context) && key != null && key.getAction() == KeyEvent.ACTION_DOWN && key.getRepeatCount() == 0)
            record(context, "media_button_" + KeyEvent.keyCodeToString(key.getKeyCode()));
    }

    static void transport(Context context, String action) {
        if (enabled(context)) record(context, "media_transport_" + action);
    }

    static void record(Context context, String event) {
        PowerManager power = context.getSystemService(PowerManager.class);
        KeyguardManager keyguard = context.getSystemService(KeyguardManager.class);
        String state = power != null && !power.isInteractive() ? "screen_off" :
            keyguard != null && keyguard.isKeyguardLocked() ? "locked" : "unlocked";
        String entry = event + "_" + (activityResumed ? "resumed" : "paused") + "_" + state;
        Diagnostics.record(context, "spen", entry, null);
        Log.i("CueRelaySpen", entry);
    }

    private SpenProbe() { }
}

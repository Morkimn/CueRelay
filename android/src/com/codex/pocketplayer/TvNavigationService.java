package com.codex.pocketplayer;

import android.accessibilityservice.AccessibilityService;
import android.graphics.Rect;
import android.os.Build;
import android.view.View;
import android.view.accessibility.AccessibilityEvent;
import android.view.accessibility.AccessibilityNodeInfo;

public final class TvNavigationService extends AccessibilityService {
    static final String ENABLED = "tv-navigation-enabled";
    static volatile TvNavigationService instance;

    @Override protected void onServiceConnected() { instance = this; }
    @Override public void onAccessibilityEvent(AccessibilityEvent event) { }
    @Override public void onInterrupt() { }
    @Override public void onDestroy() {
        if (instance == this) instance = null;
        super.onDestroy();
    }

    boolean press(String key) {
        if (!Pairing.prefs(this).getBoolean(ENABLED, false)) return false;
        if ("back".equals(key)) return performGlobalAction(GLOBAL_ACTION_BACK);
        if ("home".equals(key)) return performGlobalAction(GLOBAL_ACTION_HOME);
        if ("power".equals(key)) return supportsPowerMenu() && performGlobalAction(GLOBAL_ACTION_POWER_DIALOG);
        final int direction;
        final int systemAction;
        switch (key) {
            case "up": direction = View.FOCUS_UP; systemAction = GLOBAL_ACTION_DPAD_UP; break;
            case "down": direction = View.FOCUS_DOWN; systemAction = GLOBAL_ACTION_DPAD_DOWN; break;
            case "left": direction = View.FOCUS_LEFT; systemAction = GLOBAL_ACTION_DPAD_LEFT; break;
            case "right": direction = View.FOCUS_RIGHT; systemAction = GLOBAL_ACTION_DPAD_RIGHT; break;
            case "select": direction = 0; systemAction = GLOBAL_ACTION_DPAD_CENTER; break;
            default: return false;
        }
        if (Build.VERSION.SDK_INT >= 33 && supportsSystemAction(systemAction) && performGlobalAction(systemAction)) return true;
        AccessibilityNodeInfo root = getRootInActiveWindow();
        if (root == null) return false;
        try {
            AccessibilityNodeInfo focused = root.findFocus(AccessibilityNodeInfo.FOCUS_INPUT);
            if (focused == null) return direction != 0 && focusFirst(root, new int[]{64});
            try {
                if (direction == 0) return click(focused);
                AccessibilityNodeInfo to = focused.focusSearch(direction);
                if (to != null) {
                    try {
                        if (!to.equals(focused) && to.isVisibleToUser() && to.performAction(AccessibilityNodeInfo.ACTION_FOCUS)) return true;
                    } finally { to.recycle(); }
                }
                return focusNearest(root, focused, direction);
            } finally { focused.recycle(); }
        } finally { root.recycle(); }
    }

    boolean supportsPowerMenu() {
        return Build.VERSION.SDK_INT < 30 || supportsSystemAction(GLOBAL_ACTION_POWER_DIALOG);
    }

    private boolean supportsSystemAction(int id) {
        for (AccessibilityNodeInfo.AccessibilityAction action : getSystemActions())
            if (action.getId() == id) return true;
        return false;
    }

    private static boolean focusNearest(AccessibilityNodeInfo root, AccessibilityNodeInfo focused, int direction) {
        Rect origin = new Rect();
        focused.getBoundsInScreen(origin);
        if (origin.isEmpty()) return false;
        try (FocusCandidate candidate = new FocusCandidate(origin, direction)) {
            candidate.scan(root);
            return candidate.node != null && candidate.node.performAction(AccessibilityNodeInfo.ACTION_FOCUS);
        }
    }

    private static final class FocusCandidate implements AutoCloseable {
        private final Rect origin, bounds = new Rect();
        private final int direction;
        private int remaining = 128;
        private long score = Long.MAX_VALUE;
        private AccessibilityNodeInfo node;

        FocusCandidate(Rect origin, int direction) {
            this.origin = origin;
            this.direction = direction;
        }

        void scan(AccessibilityNodeInfo item) {
            remaining--;
            if (item.isEnabled() && item.isFocusable() && item.isVisibleToUser()) {
                item.getBoundsInScreen(bounds);
                boolean horizontal = direction == View.FOCUS_LEFT || direction == View.FOCUS_RIGHT;
                int dx = bounds.centerX() - origin.centerX(), dy = bounds.centerY() - origin.centerY();
                int along = horizontal ? dx : dy;
                if (direction == View.FOCUS_LEFT || direction == View.FOCUS_UP) along = -along;
                int across = Math.abs(horizontal ? dy : dx);
                long distance = (long) along * along + 4L * across * across;
                if (!bounds.isEmpty() && along > 0 && distance < score) {
                    close();
                    node = AccessibilityNodeInfo.obtain(item);
                    score = distance;
                }
            }
            for (int i = 0; i < item.getChildCount() && remaining > 0; i++) {
                AccessibilityNodeInfo child = item.getChild(i);
                if (child == null) continue;
                try { scan(child); } finally { child.recycle(); }
            }
        }

        @Override public void close() {
            if (node != null) node.recycle();
            node = null;
        }
    }

    private static boolean click(AccessibilityNodeInfo node) {
        if (node.isClickable()) return node.performAction(AccessibilityNodeInfo.ACTION_CLICK);
        AccessibilityNodeInfo parent = node.getParent();
        if (parent == null) return false;
        try { return parent.isClickable() && parent.performAction(AccessibilityNodeInfo.ACTION_CLICK); }
        finally { parent.recycle(); }
    }

    private static boolean focusFirst(AccessibilityNodeInfo node, int[] budget) {
        if (--budget[0] < 0) return false;
        if (node.isVisibleToUser() && node.isFocusable() && node.performAction(AccessibilityNodeInfo.ACTION_FOCUS)) return true;
        for (int i = 0; i < node.getChildCount() && budget[0] > 0; i++) {
            AccessibilityNodeInfo child = node.getChild(i);
            if (child == null) continue;
            try { if (focusFirst(child, budget)) return true; }
            finally { child.recycle(); }
        }
        return false;
    }
}

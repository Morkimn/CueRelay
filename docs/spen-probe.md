# S Pen Remote experiment

The Android Dev build exposes **Settings → Connection → TV → S Pen Remote**. Enable CueRelay Dev in Samsung's **Settings → Advanced features → S Pen → Air actions → App actions** as well. Then close the settings panel and return to the CueRelay screen.

Samsung's Air Actions framework maps recognized gestures to key events on CueRelay's foreground activity. The probe records `air_slot_…` for the mapped slots and `unmapped_key_scan_…` if Android delivers an unknown key. The Galaxy S24 Ultra delivered `KEYCODE_UNKNOWN` for function-key mappings, but real single and double presses reached CueRelay as Page Up and Page Down. The probe uses D-pad arrows for swipes and Move Home/End for circles. The slot names describe the default mapping: changing it in Samsung settings changes which physical gesture reaches a slot. A keyboard or ADB can exercise the same keys, so a recorded key alone cannot prove it came from the pen. The raw S Pen Remote SDK is a separate foreground-only option for motion and button data. [Air Actions](https://developer.samsung.com/galaxy-spen-remote/air-actions.html) · [Samsung SDK FAQ](https://developer.samsung.com/galaxy-spen-remote/faq.html)

The existing Android MediaSession represents Windows playback. With the probe enabled, it records media button events and transport callbacks before performing their original behavior. A media callback does not identify a physical pen and may come from headphones or system controls. This session needs an available Windows playback source and enabled system media controls. It is not a TV session. [Android media-button routing](https://developer.android.com/media/legacy/media-buttons)

In S Pen Remote settings, assign commands to gestures and turn on **Send commands to TV** when ready. It is off by default. CueRelay submits these commands to the already paired TV through `TvController` only from the foreground Remote tab. With command sending disabled, the same switch can be used to log events without controlling the TV. No TV update, new foreground service, Bluetooth permission, or root is required for this feature.

## Physical-device checks

On the Galaxy S24 Ultra, physical single press, double press and left swipe all reached CueRelay while it was visible and unlocked. The left swipe was confirmed after mapping it to `DPAD_LEFT`.

Try a single press, double press and a swipe in each state: CueRelay visible, another app visible, screen on and locked, and screen off. For the media route, repeat with CueRelay's Windows session actively playing and compare against a known media-button input. Filter **Settings → Diagnostics** for component `spen`, or use `adb logcat -s CueRelaySpen:I`. The entries include the activity state and screen state observed when the callback arrived. Samsung documents app-specific Air Actions as foreground-only. Background or locked-screen media delivery must be verified on the target One UI version.

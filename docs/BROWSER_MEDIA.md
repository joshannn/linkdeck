# Chromium browser media

LinkDeck can list media tabs from Chrome and Chromium based browsers alongside native Windows System Media Transport Controls (SMTC) sessions. Browser media appears in the existing PC player selector on Android and can be controlled from the paired phone.

## Set up

1. Start the LinkDeck Windows host and open its tray menu.
2. Select **Browser Media Extension Setup...** and copy the extension folder path and per-PC token.
3. In Chrome or Edge, open the browser's Extensions page, enable Developer mode, and choose **Load unpacked**. Select the copied `browser-extension` folder.
4. Open the extension's **Options** page, paste the token, and save.
5. Play audio or video in a browser tab. That tab appears as `Browser · <site>` in the LinkDeck player selector.

The unpacked files are copied to the Windows app output and publish folders. The Windows installer includes them in its normal recursive app file set.

## Controls and metadata

The extension reads the page's `navigator.mediaSession` metadata and the current HTML `<audio>` or `<video>` element. It reports title, artist, album, position, duration, and playing state. LinkDeck can send play, pause, toggle, stop, seek, and relative seek commands to the selected tab. Next and previous use common YouTube, Spotify Web, and SoundCloud page controls when those controls are available.

Artwork is not currently relayed from browser tabs. Browser-specific next/previous controls can vary by site; a site with custom controls may support play, pause, and seek but not skip.

## Trust and privacy

- The extension connects only to `127.0.0.1:17162`; this bridge is separate from the paired phone's TLS connection.
- Windows accepts only the pinned Chromium extension origin and a random per-PC token stored under `%LOCALAPPDATA%\LinkDeck\browser-extension-token.txt`.
- The extension's manifest requests access to all web tabs so it can discover their media state. It sends only the media metadata, playback position/state, and site hostname needed for the player list; it does not read page text or send page contents.
- Browser media bridge failures are logged under `BrowserMediaBridge`; native SMTC media remains available if the listener cannot start.

## Validation

Windows protocol tests include a local WebSocket integration check for the pinned extension origin, valid-token state submission, and command delivery. A live Chrome/Edge session still requires loading the unpacked extension and granting its site access in that browser profile.

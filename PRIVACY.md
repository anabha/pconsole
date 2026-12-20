# Privacy Policy

**Play Console Native (`PlayConsoleNative`)**  
*Last updated: December 20, 2026*

## 1. Data Collection & Telemetry

Play Console Native does not collect, track, sell, or transmit any personal data, usage analytics, crash telemetry, or advertising identifiers to the developer or any third party.

## 2. Local Storage & Credentials

All configuration files, tracked app metadata, Google Cloud Service Account JSON keys, and WebView2 browser session data (cookies and sign-in state) are stored exclusively on your local computer inside:

```text
%LocalAppData%\PlayConsoleNative\
```

Credentials are never transmitted to any server owned by the developer and are never included in the source repository or build outputs.

## 3. Direct Communication with Google Services

The application communicates directly from your device with official Google services:

- Google Play Developer APIs (`AndroidPublisher v3` and `PlayDeveloperReporting v1beta1`)
- `https://play.google.com/console` (and `https://accounts.google.com` during sign-in inside WebView2)

Your use of those services is governed by Google's Privacy Policy: <https://policies.google.com/privacy>.

## 4. Deleting Your Data

You can remove all locally stored data and credentials at any time by deleting the `%LocalAppData%\PlayConsoleNative\` folder and uninstalling the application.

## 5. Contact

For privacy questions or security reports, open an issue at <https://github.com/anabha/pconsole/issues> or email `tyson323@gmail.com`.

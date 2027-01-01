# USB receivers as the implement's GPS (temporary)

For testing only, desktop app only. Network IO › Implement GPS › *USB receivers (temporary test)…*.

- **One receiver**: its GGA and RMC lines become a `$PANDA` sent to UDP 9990 on this computer (position only, no roll).
- **Two receivers**, as the AiO board does it (renatorgr/Boards, `zDualF9P.ino`): the first F9P (right antenna) is the moving
  base. Its RTCM 4072 goes to the second F9P (left), whose UBX-NAV-RELPOSNED gives the heading (+ 90°) and the roll
  (-asin(down / length)), used only with an RTK fixed carrier solution. Sent as `$PAOGI`.
- The app's corrections (UDP 2233, switch on *Broadcast corrections* in Network IO) go to the first receiver only.
- Each receiver is set up in RAM when connected (USB output on, 10 Hz, the messages above; UBX-CFG-VALSET, keys in
  `UsbUbxConfig`). **Not tested on a receiver yet.**

## Take it out
Delete: `Platforms/AgOpenWeb.Desktop/Services/UsbImplementGpsService.cs`, `Shared/AgOpenWeb.Models/GPS/UsbImplementGps.cs`,
`Shared/AgOpenWeb.Services/Implement/IUsbImplementGps.cs`, `wwwroot/js/usb-implement-gps.js`, `wwwroot/css/usb-implement-gps.css`,
`Tests/AgOpenWeb.Models.Tests/UsbImplementGpsTests.cs`; and the lines marked `TEMPORARY (Docs/USB_IMPLEMENT_GPS.md)` in
`ServiceCollectionExtensions.cs` (Desktop), `RemoteServerHost.cs`, `RemoteServerWiring.cs` and `index.html`. Then
`Tools/i18n-extract.py`.

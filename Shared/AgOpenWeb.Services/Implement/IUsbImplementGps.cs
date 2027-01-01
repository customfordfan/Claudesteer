// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

namespace AgOpenWeb.Services.Implement;

/// <summary>TEMPORARY (Docs/USB_IMPLEMENT_GPS.md): one or two plain u-blox receivers on USB as the implement's GPS. Only
/// the desktop head has it (it opens the serial ports); a head without it gives none and the page says so.</summary>
public interface IUsbImplementGps
{
    /// <summary>The state as JSON for the page: ports found, what is connected, counts, heading, errors.</summary>
    string Json { get; }

    /// <summary>A command from the screen in control (<c>refresh</c>, <c>connect</c> with "portA|portB|mode", <c>disconnect</c>).
    /// Returns a short message for the page, "" for none.</summary>
    string Command(string command, string argument);
}

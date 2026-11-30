# HFLink for JS8Call

HFLink in MeshCore Command sets up and starts the JS8Call modem on the same PC. Other stations can exchange plain-text messages with you using standard JS8Call.

## Connect to JS8Call

1. Open **HFLink**. If **Install JS8Call…** appears, select it to download the official Windows installer and open setup.
2. Open **HFLink → Settings** and select your station callsign, grid, radio receive and transmit audio, and PTT method. HFLink supports VOX or RTS/DTR on a COM port. Set the dial frequency and USB mode on the radio.
3. Choose **Save and start modem**. Command starts JS8Call in the background with its own profile and local connection. Close any standalone JS8Call session before starting the HFLink modem so it can open the radio devices.
4. The **waterfall** reads the same Windows receive device you chose in HFLink. **Back to radio** keeps the modem listening and can show a Windows notification when a message arrives. Closing Command stops the modem it started.

The official engine can also be installed from the [JS8Call downloads page](https://js8call.com/downloads.html). The earlier [2.0.60 release](https://github.com/Nortag82/MeshCore-Command/blob/v2.0.60/docs/HFLINK.md) uses a separately started JS8Call session.

## Inbox and heard stations

- **Inbox** shows directed messages and imports incoming messages from the local JS8Call inbox. To send, enter a callsign and message, press **Enter** or select **Send direct…**, and confirm.
- **Contacts** lists stations JS8Call hears and shows their last-heard times, available signal reports and reported Maidenhead locators. The map beside the list includes a built-in offline world basemap with country boundaries and names. Select a callsign to centre its approximate Maidenhead location. The map also shows the country or territory when the centre of that grid square falls on mapped land. Choose **Show all on map** to fit all located contacts. Use **Online map** for OpenStreetMap tiles or **Offline map** to return to the bundled world map. If you have a regional offline map selected in Command, turn it on using the HFLink map’s layer control while offline. Contacts without a locator still appear in the list. Choose **Message station** to address the selected callsign.
- Tick **Command contact** in a callsign’s row when you know they use MeshCore Command. Leave it unticked for a JS8Call contact. HFLink saves the choice with the callsign. Current messages still use standard JS8, including messages to Command contacts.
- **Submitted to JS8Call** means HFLink handed the message to the modem. Use JS8Call to see transmit progress.
- **Delete message…** removes the selected entry from local HFLink history after confirmation. Manage the standalone JS8Call inbox in JS8Call.
- If this PC has old Mercury or original HFLink messages, open **Settings → Legacy message archive…** to view them.

## Chat

Select **Broadcast** at the top of HFLink to open **Chat** and start a broadcast draft. Type the message, select **Broadcast…** or press **Enter**, and confirm. JS8Call sends your callsign and text addressed to the group shown beside the composer. The default is `@ALLCALL`. You can set a shared group in **HFLink → Settings**. An ordinary broadcast does not request an acknowledgement.

To repeat a broadcast, set **Repeat broadcast text** and **Repeat interval (minutes)** in **HFLink → Settings**, then choose **Start repeat…** on **Chat** and confirm the group, text and dial. The first send is after one interval. HFLink skips an interval if the modem is busy or its transmit queue cannot be checked. Use **Stop repeat** to end the schedule, or **Stop TX** to stop the schedule and request a transmit halt. Repeat settings are saved. Starting Command never arms them automatically. Stop the schedule before tuning the radio manually.

If the native decoder is available, open **HF Lab** in HFLink to decode a WAV or to start a separate receive-only decode using the HFLink audio input. [Native decoder details](../MeshCore%20Windows/Js8Native/README.md)

**Chat** shows saved public broadcasts and recent transmissions heard on the band. It joins live frames marked by the modem and shows gaps when pieces are missing. Select **Hide heartbeats** to filter heartbeat traffic or **Search** to find keywords in saved Chat. **Inbox**, at the right, shows messages addressed to you.

Set **Heartbeat interval** in **HFLink → Settings** and choose **Start heartbeat…** on the HFLink toolbar to schedule a standard JS8 heartbeat with your callsign and four-character Maidenhead locator. The first attempt is after one interval, and busy intervals are skipped. **Stop heartbeat** ends the schedule. Starting Command leaves it off. Select **HB Now** on the toolbar to submit one heartbeat when the modem is idle. JS8Call handles transmission timing and the repeat schedule keeps its current setting.

HFLink keeps Inbox and Chat history on this PC. **Show earlier activity** loads another page of band decodes. Direct and public drafts are restored after you leave and reopen HFLink.

## TX audio level

The **TX audio level** slider is at the top of **HFLink → Settings**. Move left to reduce the output sent to the radio, or right to increase it. **0 dB** is full modem audio. Command applies the saved level when it restarts the managed modem. The slider controls audio drive and does not read the radio’s ALC meter.

## Dial frequency

In **HFLink → Settings**, choose a **JS8Call band** to fill in its standard USB dial frequency. **Dial frequency (MHz)** also accepts a custom value. Use **Dial…** on the toolbar for a quick manual frequency change. If you use manual tuning, set the radio to the same frequency. On an FT-450 with a serial cable attached to its CAT jack, set the **FT-450 CAT COM port** and match the radio's CAT baud rate in HFLink Settings. Once the modem connects, use **Dial…** to request a retune and check the radio's display. If the CAT and PTT interfaces share the same port, choose **CAT** PTT. RTS/DTR PTT can use a separate COM port.

## Relay inbox

While your station is on air, JS8Call can save messages addressed to you while you are away. If your station is off air, agree on a reachable relay that supports JS8Call message storage and inbox requests.

1. Enter the relay's callsign in **HFLink → Settings**.
2. To leave a message with the relay, address it to the recipient in **Inbox**, choose **Leave at relay…**, and confirm.
3. To look for your own messages, choose **Check relay** and confirm. If the relay replies with a message ID, choose **Retrieve message** and confirm.

Relay requests are on-air transmissions. HFLink checks your local JS8Call inbox automatically while connected.

[JS8Call user guide](https://js8call.com/JS8Call-improved/d6/d14/md_docs_2user__guide_2JS8Call__User__Guide.html) · [JS8Call TCP API](https://js8call.com/JS8Call-improved/d7/d15/md_docs_2API.html)

See the [Mercury-based HFLink guide](https://github.com/Nortag82/MeshCore-Command/blob/v2.0.59/docs/HFLINK.md) for Windows 2.0.59.

## HF Lab

Choose **gfsk8-modem-clean** in HF Lab to decode a WAV or listen on the selected receive audio input. The **JS8Call v3.0.3** option is available for comparison with the same audio and mode.

To transmit, choose **gfsk8-modem-clean**, select the speed and audio offset, enter a callsign or **@ALLCALL**, and choose **Transmit test…**. The confirmation shows the configured USB dial and audio offset. The lab uses the audio output, TX level and VOX, RTS or DTR setting from HFLink Settings. Set the radio dial manually for this test. The radio is used for one transmission at a time, so the managed JS8Call modem pauses during the lab test and resumes afterwards. Any repeating broadcasts or heartbeats need to be started again. **Stop test TX** or the toolbar **Stop TX** cancels the test. HF Lab test transmissions use standard JS8 frames and display local transmission status.

# HFLink for JS8

HFLink uses the bundled gfsk8 modem. Stations running JS8Call can exchange standard JS8 messages with it.

## Set up HFLink

1. Open **HFLink → Settings** and enter your callsign and Maidenhead locator. Choose the radio's receive and transmit audio devices, then select the PTT method for your interface. The bundled modem supports VOX, RTS, DTR and CAT PTT for the IC-7610 and supported Hamlib models.
2. Choose the JS8 transmit speed and a band preset. With manual tuning, set your radio to the displayed dial frequency in USB.
3. Choose **Save and start modem**. HFLink listens with the bundled modem and returns to receive after transmitting.

Enable **Decode all JS8 speeds (MULTI)** under **HFLink → Settings** to receive Slow, Normal, Fast, Turbo and Ultra on the same dial frequency. Manual sends use the configured transmit speed. Automatic replies can match the speed received. Chat and Inbox show a **Speed** column, and opening a received message shows its decoded speed when recorded. Older messages may have no saved speed.

Use **Check setup…** on the HFLink toolbar to read the CAT dial, see the selected input’s recent peak level and check for decoded activity. The check sends no PTT or tuning commands. When CAT PTT confirms the radio has returned to receive after a transmission, the toolbar shows **Radio confirmed RX**.

With **Yaesu FT-450** selected from the Hamlib list, **Tune antenna…** beside the band dropdown starts the radio’s antenna tuner after you confirm. It uses the current dial and briefly transmits a carrier. The radio must have a compatible tuner configured. Check the radio’s tuner indicator and SWR to verify the match. **Stop TX** requests cancellation.

**Back to radio** keeps HFLink listening while you use MeshCore Command. HFLink remembers the waterfall visibility and **Hide heartbeats** filter when you reopen the app.

Select **Split view** beside **HFLink** in the board toolbar to open both views side by side. Drag the divider to resize them. Select **Close split view** or the toolbar toggle to return to a full-width MeshCore view while HFLink continues listening. Right-click **HFLink** and select **Undock HFLink** to use a separate window. Select **Dock HFLink** in that window to bring it back into MeshCore Command.


### Icom IC-7610 over USB

1. Connect the radio’s rear **USB 1** port to the PC. In Windows Device Manager, find the COM port for the Icom USB serial port **A**. Use the radio’s USB audio device for both input and output.
2. On the radio, set **DATA1 MOD** to **USB**. In the radio’s CI-V settings, use the factory address **98h** unless you’ve changed it. Match the radio’s USB CI-V baud rate in HFLink. For **115200**, set **CI-V USB Port** to **Unlink from [REMOTE]**. Keep **Split** off.
3. In **HFLink → Settings**, select **Icom IC-7610** as the **CAT radio**, enter the COM port, baud rate and hexadecimal address, and select **CAT** as the **PTT method**. Choose a band and select **Save and start modem**.

HFLink sets the dial and USB-D1 (FIL1) when the modem starts and when you change bands. Before sending, it checks that the radio is in receive, Split is off and the dial matches HFLink. CAT PTT commands return the radio to receive after a send or **Stop TX**. If the radio does not confirm RX, HFLink stops further sends and displays a warning. See the [Icom IC-7610 reference guide](https://www.icomjapan.com/support/manual/1745/) and [basic manual](https://www.icomeurope.com/wp-content/uploads/2019/07/IC-7610_ENG_Basic_3.pdf).

### Other radios with Hamlib

Select your radio model under **HFLink → Settings → CAT radio**. The list comes from the Hamlib version bundled with MeshCore Command, which also provides many of the models in JS8Call. Type the manufacturer or model to jump to a match. Select the Windows CAT COM port and use **Radio default** for the baud rate, or choose the rate configured on the rig. Choose **CAT** for models that support CAT PTT, or configure VOX, RTS or DTR for your interface. For a Hamlib rig using a serial cable without RTS/CTS handshaking, select **CAT flow control → Disable RTS/CTS handshaking**. On a Yaesu FT-450 using a three-wire CAT cable, also set the radio’s **CAT RTS** to **DISABLE**. This setting is separate from RTS or DTR PTT on a different COM port.

HFLink changes the dial over CAT and checks the radio’s frequency before sending. Set USB or the appropriate USB data mode and audio routing on the radio. Hamlib models are exposed here for serial COM connections. Check each model’s capabilities for CAT PTT and split readback. [Hamlib supported radios](https://github.com/Hamlib/Hamlib/wiki/Supported-Radios) · [Bundled Hamlib 4.7.2 and source](https://github.com/Hamlib/Hamlib/releases/tag/4.7.2)

### Select a receive audio channel

In **HFLink → Settings → Receive audio channel**, choose **Mix to mono**, **Left** or **Right**. The decoder, waterfall and RX peak meter use the selected audio. HFLink decodes one input channel at a time.

On the IC-7610, turn on **Dualwatch** and choose a **2-channel** recording format for **USB Audio CODEC** in Windows sound settings to use the two receiver feeds. Then choose **Left** for Main or **Right** for Sub. The audio selector does not switch CAT’s active VFO. For two-way messaging or auto-replies, make sure the receiver you selected is on the same dial frequency as HFLink and the radio’s transmit VFO.

## Inbox and heard stations

- **Inbox** shows directed messages received by HFLink. To send, enter a callsign and message, press **Enter** or select **Send direct…**, and confirm.
- **Contacts** lists stations HFLink hears and shows their last-heard times, available signal reports and reported Maidenhead locators. Select a contact to see when they were last heard, the SNR HFLink measured, the latest SNR they reported to your callsign, and the last speed that got a receipt. Use the search field above the list to filter by callsign or locator. Clear the field to restore the full list. The map beside the list includes a built-in offline world basemap with country boundaries and names. Select a callsign to centre its approximate Maidenhead location. The map also shows the country or territory when the centre of that grid square falls on mapped land. Choose **Show all on map** to fit all located contacts. Use **Online map** for OpenStreetMap tiles or **Offline map** to return to the bundled world map. If you have a regional offline map selected in Command, turn it on using the HFLink map’s layer control while offline. Contacts without a locator still appear in the list. Choose **Message station** to address the selected callsign.
- Tick **Command contact** in a callsign’s row when you know they use MeshCore Command. HFLink saves the choice with the callsign. **Send standard JS8** remains available for any contact.
- While sending a direct message, the Inbox status shows **Waiting for TX slot**, **On air**, or which piece is being retried. **Awaiting ACK** means HFLink sent the message and is listening for an acknowledgement.
- In **HFLink → Settings → Heartbeat retry**, enable automatic retries for standard direct messages. If the bundled modem hears the recipient's heartbeat on the original dial frequency, HFLink can retry the saved message once. The message must have been awaiting an ACK for at least two minutes and no longer than a day. HFLink skips the retry if the ACK arrives or if multiple recent messages could match the same ACK. Use **Resend** in Inbox for another attempt.
- With **Allow HFLink to acknowledge incoming messages** enabled, HFLink queues an ACK as soon as it receives and saves a complete direct JS8 message with a valid checksum. The ACK uses the caller’s audio offset when possible. It can go out while the message is still unread.
- If the standalone JS8Call app is open, HFLink blocks transmission and keeps your draft or the prior status of a message you tried to resend. Close JS8Call before trying again.
- **Delete message…** removes the selected entry from local HFLink history after confirmation.
- If this PC has old Mercury or original HFLink messages, open **Settings → Legacy message archive…** to view them.

### Contact statistics

Open **Stats** next to **Inbox**. A station counts as a two-way contact if any of these apply.

- It acknowledged one of your direct messages.
- Your saved Inbox contains a received message and a sent or submitted message for that station.
- It sent a JS8 heartbeat signal report addressed to your callsign. These appear in **HB**, separately from direct-message **ACKs**.

Select a highlighted country on the map or in the tally to filter the contacts list. Use **Show all contacts** to clear the filter. HFLink estimates the location using the latest reported Maidenhead grid. For offshore centres, it uses a country when the sampled land points agree. Stations without a usable location appear as **Unknown** in the contact list.

### Confirmed messages between Command contacts

Both stations must mark each other as a **Command contact** and match band and JS8 speed. On the receiving station, enable **Allow HFLink to acknowledge incoming messages**. Select the station in Inbox or Contacts, then click **Check Command link…**. Once that station answers, **Send confirmed…** is available for 20 minutes on that band and speed. Confirmed messages support up to 32 characters with earlier Command clients.

The receiver sends a receipt carrying the message ID after it saves the full text. An exact receipt changes only its matching Outbox entry to **Sent and Received**. **Resend** reuses the ID so the receiver can send the receipt again without another Inbox entry. Recheck the link after restarting HFLink if you need to resend. With two clients that support numbered pieces, confirmed messages can be up to **96 characters**. Messages over 32 characters are split into pieces. The receiver saves the pieces it gets and shows the message only after the full text passes an integrity check. If a piece or receipt went missing, select **Resend** on the original dial frequency. HFLink asks the other station which pieces it already has and sends only the missing ones. If a report does not arrive, the message stays available to resend. The receiver retains partial transfers across restarts for up to seven days, subject to its 64-transfer storage limit.

To try Fast, both stations can enable **Command auto speed** in **Settings** and select **Normal** as their base JS8 speed. HFLink listens for Command traffic in Fast alongside Normal. After a successful Normal link check, it can send one Fast probe. A confirmed response enables **Send confirmed (Fast)…** for 20 minutes on that band. If Fast gets no response, HFLink offers Normal after the probe times out. **Resend** uses the configured base speed and the original message ID. Standard JS8 sends use the configured transmit speed.

## Calling CQ

Select **CQ…** on the HFLink toolbar and confirm to send one standard JS8 CQ to `@ALLCALL`. HFLink uses the callsign and the first four characters of the Maidenhead locator in **Settings**. For example, JS8Call would display `IK0CHU: @ALLCALL CQ CQ CQ JN62` for station IK0CHU at grid JN62AB. Your CQ appears under **Chat**.

## Automatic CQ replies

In **HFLink → Settings**, enable **Automatically answer @ALLCALL CQ on this band**. Enter up to 24 characters in **Station info (sent over HF)** and save. HFLink answers general CQs with a directed JS8 reply containing the caller's measured signal report, your grid and any station info you entered. **Chat** shows the full outgoing text as **CQ reply TX**. For example, if MM0ZFG calls CQ and MM7MXN hears it at −12 dB, the reply looks like this.

```text
MM7MXN: MM0ZFG TU 4 CQ SNR -12 GRID IO75 FT-450 DIPOLE
```

CQ replies run while the modem is listening, including when you return to the board view. HFLink queues at most one CQ reply per minute and one per callsign every ten minutes. Enable the option again after changing the band in HFLink, stopping the modem or restarting MeshCore Command. Station info is saved.

## Chat

Chat shows received band activity and saved outgoing messages. The **Activity** column labels your sends as **Direct TX**, **Relay TX**, **Public TX** or **CQ reply TX**. Use **Inbox** to manage directed-message delivery and resends.

Open **Chat** in HFLink to start a broadcast draft. Type the message, select **Broadcast…** or press **Enter**, and confirm. HFLink sends your callsign and text addressed to the group shown beside the composer. The default is `@ALLCALL`. You can set a shared group in **HFLink → Settings**. An ordinary broadcast does not request an acknowledgement.

To repeat a broadcast, set **Repeat broadcast text** and **Repeat interval (minutes)** in **HFLink → Settings**, then choose **Start repeat…** on **Chat** and confirm the group, text and dial. The first send is after one interval. HFLink skips an interval if the modem is busy. Use **Stop repeat** to end the schedule, or **Stop TX** to stop the schedule and request a transmit halt. Repeat settings are saved. Starting Command never arms them automatically. Stop the schedule before tuning the radio manually.

Chat joins received frames when it can match them and shows gaps where parts are missing. Select **Hide heartbeats** to filter heartbeat traffic or **Search** to find keywords in saved Chat.

Double-click a row in **Chat** or **Inbox** to read the saved text in a separate window. You can scroll, select and copy it. Press **Esc** to close the reader. A partial band decode opens with the text HFLink recovered. The **CQ reply TX** row records the full text of an outgoing automatic reply.

Set **Heartbeat interval** in **HFLink → Settings** and choose **Start heartbeat…** on the HFLink toolbar to schedule a standard JS8 heartbeat with your callsign and four-character Maidenhead locator. The first attempt is after one interval, and busy intervals are skipped. **Stop heartbeat** ends the schedule. Starting Command leaves it off. Select **HB Now** on the toolbar to submit one heartbeat when the modem is idle. HFLink handles transmission timing and the repeat schedule keeps its current setting.

HFLink keeps Inbox and Chat history on this PC. **Show earlier activity** loads another page of band decodes. Direct and public drafts are restored after you leave and reopen HFLink.

## Radio audio levels

The **TX audio** slider next to the waterfall saves as you adjust it. The bundled modem uses the saved level on the next transmission. Move left to reduce audio drive. **0 dB** is full digital audio, using the same attenuation reference as JS8Call. For the same drive as before this calibration change, lower the HFLink slider setting by about 9 dB. Check the radio’s power output and ALC while transmitting.

The **Windows input level** slider adjusts the selected radio capture device for Windows, including other apps that use that device. Watch the **RX peak** meter while receiving. If it repeatedly shows **near clip**, reduce the input level or the radio’s audio output. The meter shows peak audio in dBFS.

Click **Auto RX level** during a normal received signal. HFLink samples five seconds of audio and makes one bounded adjustment to the Windows input gain. Run it again if the level still needs work. If the input is silent or too quiet to measure, HFLink leaves the gain alone. **Auto RX level** does not key the radio. Set TX audio separately using the radio’s ALC meter.

## Dial frequency

In **HFLink → Settings**, choose a **JS8Call band** to fill in its standard USB dial frequency. **Dial frequency (MHz)** also accepts a custom value. Use the band dropdown on the toolbar to switch to a preset. Tune the radio to the displayed frequency in USB when using the native modem.

## Relay inbox

While your station is on air, HFLink saves received messages addressed to you. If your station is off air, agree on a reachable relay that supports JS8Call message storage and inbox requests.

1. Enter the relay's callsign in **HFLink → Settings**.
2. To leave a message with the relay, address it to the recipient in **Inbox**, choose **Leave at relay…**, and confirm.
3. To look for your own messages, choose **Check relay** and confirm. If the relay replies with a message ID, choose **Retrieve message** and confirm.

Relay requests are on-air transmissions. HFLink listens for relay responses and messages addressed to your station.

[JS8Call user guide](https://js8call.com/JS8Call-improved/d6/d14/md_docs_2user__guide_2JS8Call__User__Guide.html) · [JS8Call TCP API](https://js8call.com/JS8Call-improved/d7/d15/md_docs_2API.html)

See the [Mercury-based HFLink guide](https://github.com/Nortag82/MeshCore-Command/blob/v2.0.59/docs/HFLINK.md) for Windows 2.0.59.

## HF Lab diagnostics

For modem testing, launch `MeshCore.Windows.Preview.exe` with `--native-candidate --hf-lab` to show the diagnostic tab when the decoder is available. Normal operation uses the bundled modem directly.

Choose **gfsk8-modem-clean** in HF Lab to decode a WAV or listen on the selected receive audio input. The **JS8Call v3.0.3** option is available for comparison with the same audio and mode.

To transmit, choose **gfsk8-modem-clean**, select the speed and audio offset, enter a callsign or **@ALLCALL**, and choose **Transmit test…**. The confirmation shows the configured USB dial and audio offset. The lab uses the audio output, TX level and PTT setting from HFLink Settings. With an IC-7610 selected, the radio dial must match HFLink. With manual tuning, set the dial on the radio before the test. HFLink shares the radio between normal messaging and HF Lab. Normal reception continues automatically after the test. **Stop test TX** or the toolbar **Stop TX** cancels the test. HF Lab test transmissions use standard JS8 frames and display local transmission status.

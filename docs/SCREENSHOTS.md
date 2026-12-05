# MeshCore Command screenshots

The Windows captures use simulated signals, contacts, messages, telemetry and map objects. Map data © OpenStreetMap contributors.

For the current JS8 interface, see the [HFLink operating guide](HFLINK.md). The HFLink screenshots below show the earlier Mercury-based interface in Windows 2.0.48–2.0.53. The Messages and channel screenshots show Windows 2.0.97. The other Windows screenshots show 2.0.43.

The native firmware dialog is not pictured here. The Android images in the README use the HTML from the released Android 0.2.15 APK with a simulated bridge; they are not photographs of a phone or live radio session.

## HFLink in earlier Mercury-based releases

The right-hand panel shows the session stage and modem reports as they arrive. This simulated receive has saved a message and is waiting for receipt approval.

![HFLink session status during a simulated receive](images/native/hflink-session-status.png)

Select **Show waterfall** to see audio in the tuned receive passband. The example shows simulated signals.

![HFLink waterfall with simulated receive tones across the audio passband](images/native/hflink-waterfall.png)

The Mercury version grouped station, audio, PTT and firewall controls in **Settings**. While a Mercury receive window was open, the radio page could show incoming message notifications.

![HFLink with an incoming simulated message and receipt controls](images/native/hflink.png)

![HFLink Settings with the bundled Mercury option selected](images/native/hflink-settings.png)

![HFLink notification over the MeshCore radio page](images/native/hflink-notification.png)

## Saved Wi-Fi boards

Choose a saved board and connect beneath the list. Removing one requires confirmation.

![Saved Wi-Fi board controls](images/native/saved-wifi.png)

## Overview

Radio status, recent activity and monitored nodes.

![Overview](images/native/overview.png)

## Messages

The channel list shows Public, Hashtag and Private labels based on the saved key. **Queued · no delivery confirmation** means the local radio accepted the message for sending. Channels, including private channels, have no per-recipient delivery receipts.

![Messages showing an example private channel beside Public and Hashtag channels](images/native/messages.png)

## Edit and share channels

Open a channel and select **Edit** to change its name or shared key on the connected radio. Leave the key field blank to keep the current key.

![Channel editor above the conversation, with fields for the name and optional new shared key](images/native/channel-edit.png)

Select **Share channel** to copy a MeshCore invite link or copy the name and key for manual setup. Send private invites privately because they include the shared key.

![Share channel dialog with options to copy the invite link or the name and key](images/native/channel-share.png)

## Channel message actions

Right-click a channel message to copy its text, find or add the sender, or reply.

![Channel message actions](images/native/message-actions.png)

## Contacts

Search discovered nodes and inspect contact details.

![Contacts](images/native/contacts.png)

## Contact map

Display the last known advertised locations.

![Contact map](images/native/contact-map.png)

## Secure Situation Map

Use the floating toolbar for markers, areas, sharing and waypoints.

![Secure Situation Map](images/native/situation-map.png)

## Secure Coms Messages

Communicate with verified contacts or local groups.

![Secure Coms Messages](images/native/secure-coms.png)

## Secure message length

An inline warning explains when a message exceeds the 74-byte limit.

![Secure message length](images/native/secure-length-warning.png)

## Manage Secure Coms

Manage shared secrets and local recipient groups.

![Manage Secure Coms](images/native/secure-manage.png)

## Word alerts

Configure alerts for words seen in messages.

![Word alerts](images/native/word-alerts.png)

## Monitoring

Review example telemetry and voltage history.

![Monitoring](images/native/monitoring.png)

## Repeaters

Select a repeater and inspect its management views.

![Repeaters](images/native/repeaters.png)

## Terrain tools

Plan sites, links and estimated terrain visibility.

![Terrain tools](images/native/terrain-tools.png)

## Radio

Review radio settings and observed packet activity.

![Radio](images/native/radio.png)

## Settings

Configure the connected radio, updates and backups.

![Settings](images/native/settings.png)

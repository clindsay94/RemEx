# RemEx 4.0.1

A security fix for the PC app. Please update, on Windows and on Linux.

## What was wrong

A program running on your PC, even one without administrator rights, could connect to RemEx without pairing and use
it to start programs as administrator or to control the screen. It needed something already running on your PC;
nobody on your network or the internet could do it this way.

## What changed

Only RemEx's own window is let in without pairing now. Anything else has to pair like a phone does.

Also in this release: the documentation was checked against the code and corrected.

## Android

The phone app has not changed. The APK attached here is the 4.0.0 one, and it works with the 4.0.1 PC app without
pairing again.

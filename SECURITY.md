# Security

## Reporting a problem

Please don't write about a security problem in an issue, where everyone can read it before it is fixed. [Report it privately](https://github.com/chaika1h/WinZap/security/advisories/new): only you and WinZap's maintainer see it.

Say which version of WinZap and of Windows you have, what could go wrong, and how to make it happen. Leave out real chats, phone numbers and keys: made-up ones will do. And please wait for a version with the fix before you publish the details.

## Which versions

Only the [latest release](https://github.com/chaika1h/WinZap/releases/latest) gets fixes. Look whether the problem is still in it before you report.

## What WinZap protects, and what it doesn't

- **On the disk**, the archive of messages and the session are encrypted, with a key Windows keeps for your user account. A copy of the folder can't be opened elsewhere. A program that runs as you can ask Windows for the key as WinZap does, and photos and files you downloaded are ordinary files.
- **App lock** covers the screen and holds back notifications. It is for whoever sits down at your PC, not a second encryption.
- **Updates** are installed only when they are signed with a key that is neither on GitHub nor in WinZap. GitHub also vouches for [what each installer was built from](README.md#checking-the-installer). The installer has no certificate from Microsoft's list, so Windows warns about it the first time.
- **What others send** counts as untrusted: files, pictures, names, links. A way to run something, to read or write files, or to crash WinZap with a message is worth a report.

A problem in WhatsApp itself goes to [Meta](https://bugbounty.meta.com/), and one in the library that speaks its protocol to [whatsapp-rust](https://github.com/oxidezap/whatsapp-rust).

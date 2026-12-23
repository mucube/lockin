# Lock In

Blocks distractions for a set time. There is no stop button: once a session starts, you can
only add time or add sites. It has two parts, which work alone or together:

- **Firefox extension:** blocks distracting sites
- **LockIn.exe:** a Windows app that keeps the Discord app closed

With both installed, starting a session in either one locks both.

# Windows app

Open `LockIn.exe` and click **Set up**. After one administrator prompt it installs to
`C:\Program Files\LockIn`, adds a Start menu entry and starts a background service. During a
session the service closes Discord within about a second, every time it's opened. That includes
PTB, Canary, renamed copies and popular unofficial clients. The session carries on if you close
the window or restart the PC.

To remove it, use Settings > Apps > Lock In. It refuses while a session is running.

`LockIn.exe` isn't in the repository. To build it, install the .NET SDK and run
`dotnet build app -c Release`. The result is in `app\bin\Release\net48`.

# Firefox extension

## Try it (temporary, disappears when Firefox closes)

1. Open `about:debugging#/runtime/this-firefox`
2. Click **Load Temporary Add-on** and pick `extension/manifest.json`

## Install it for real

### 1. Sign it

Firefox only keeps extensions signed by Mozilla. Signing is free and doesn't list it publicly.

1. Sign in at <https://addons.mozilla.org/developers/> and choose **Submit a New Add-on**
2. Choose **On your own** for distribution, and upload `lockin.zip`
3. Download the signed `.xpi` when it's ready and save it here as `lockin.xpi`

`lockin.zip` isn't in the repository. Build it with
`npx web-ext build -s extension -a . -n lockin.zip -o`. After changing the code, raise `version` in
`manifest.json`, rebuild and sign again.

### 2. Make it non-removable

In an **administrator** PowerShell:

    cd C:\code\lockin
    powershell -ExecutionPolicy Bypass -File .\enforce\install.ps1 -Xpi .\lockin.xpi

Then fully quit and reopen Firefox. This applies to every Firefox profile, all the time, not
only during sessions:

- Lock In can't be removed or disabled, and also runs in private windows
- `about:config`, `about:profiles`, Troubleshoot Mode and Refresh Firefox are turned off
- Developer tools (F12) are turned off, since they can tamper with the extension. Add
  `-KeepDevTools` to keep them, at the cost of a weaker lock

To undo it, run `enforce\uninstall.ps1` the same way.

## What it can't stop

- Other browsers (including Discord's website in them), other desktop apps such as Steam, and your phone
- Starting Firefox with a new profile from the command line (it has no session running)
- Stopping the service, undoing the policies, or editing Firefox's files, with administrator rights
- Proxy or mirror sites that aren't on the list

## Good to know

- Sessions are 1 minute to 12 hours, so a typo can't lock you out for days.
- Changing the Windows clock doesn't help. During a session the time is checked against
  cloudflare.com, or google.com if that fails. Nothing about you or your browsing is sent.
- If you reopen Firefox or restart the PC offline, the time it was closed counts once you're back online.
- The site list is in `extension/sites.js`. Tests: `node --test test/lockin.test.js`
- The app's timer tests need the test build: `dotnet build app -c Release -p:GuardTest=true -o testbuild`,
  then `testbuild\LockIn.exe --test-session`. That build can't close the real Discord.

# RalfAI.PortalApp

Multi-user web chat (Blazor Server, .NET 11) on top of the RalfAI agent engine. Each user has private conversations
and a private workspace; Ralf can read attachments and create documents there, with no command execution.

## Installation / configuration: one home folder

Everything that is not code lives in a single **home folder**. The only setting the app needs is where it is:

| Setting | Meaning |
|---|---|
| `Portal:Home` (environment: `Portal__Home`) | Folder holding the files below. Relative paths are resolved against the app folder. **Required**: without it the app stops with a clear message. |

Contents of the home folder:

| Item | Purpose |
|---|---|
| `config.json` | Provider settings and keys (`AzureAIFoundry`, `OpenAI`, `Anthropic`, `Pricing`, ...). Same format as the RalfAI CLI config. |
| `portal.users.json` | Users: `{"Portal":{"Users":[{"Username":"...","PasswordHash":"..."}]}}`. Reloaded when the file changes. |
| `data/` | Conversations and workspaces, one hashed folder per user. Created on demand. `Portal:DataPath` can move it (relative to the home). |

Precedence when the same key is set twice (last wins): `appsettings.json` → `config.json` → `portal.users.json` →
environment variables → command line. So an App Service app setting still overrides a value in `config.json`.

### Local development

`appsettings.Development.json` points `Portal:Home` to `ops/portal` in the repository (git-ignored: it holds secrets).
Start it with `ops/portal/start-portal.ps1`, or `dotnet run` with `ASPNETCORE_ENVIRONMENT=Development`.

### Azure App Service

1. Mount a persistent storage path (Azure Files, or the built-in `/home`) and put `config.json` and `portal.users.json` in it.
2. Set the single app setting `Portal__Home` to that path (e.g. `/home/portal` or `/mounts/portal`).
3. Azure Files mounts do not raise file-change events reliably: set `DOTNET_USE_POLLING_FILE_WATCHER=1` so that
   changes to `portal.users.json` are still picked up without a restart.
4. Use HTTPS only (the login cookie is only as safe as the transport).

**Read-only or blob home.** The portal only *reads* `config.json` and `portal.users.json`, but it *writes* the conversations,
the cookie/antiforgery keys and (when it can) the logs. Azure Files is read/write and is the simplest home. A Blob mount
(as far as App Service documents it: Linux only, read-only) can still hold the two files if the writable parts are moved to a
writable folder with `Portal:DataPath` and `Portal:KeysPath` (absolute paths and environment variables are allowed), e.g.
`Portal:DataPath=%HOME%\data` and `Portal:KeysPath=%HOME%\keys` on Windows, `/home/data` and `/home/keys` on Linux.
If a folder is not writable the startup log says so (`[WRN] Data: ... NON scrivibile` / `Keys: ...`), and the log goes on
to `$HOME/LogFiles` anyway.

## Shell for Ralf (off by default)

Ralf can run commands in PowerShell, cmd, bash or WSL (`Shell.Run`, see `USAGE.md`). In the portal it is **off** unless the owner sets
`Portal:Shell:Enabled` to `true` (in `config.json` or as the app setting `Portal__Shell__Enabled`). It is a global switch, not a per-user
list: the commands run with the identity of the server process, whoever asked.

When enabled:

- **Every command is approved in the chat.** A card shows the shell and the exact command (line breaks drawn as such) with *Consenti una volta*,
  *Consenti sempre questo comando* (this exact command, for this conversation, until the portal restarts), *Consenti tutto fino alla fine della richiesta*
  (no more questions until Ralf finishes this request; Deny rules still apply) and *Rifiuta*. No answer in 5 minutes,
  or *Interrompi*, refuses it. `Permissions:Mode` is forced to `ask` whatever `config.json` says; `Permissions:Allow`/`Deny` still apply.
- The command's environment is scrubbed of variables whose name contains `KEY`, `SECRET`, `PASSWORD`, `TOKEN`, `CREDENTIAL` or `CONNECTIONSTRING`
  (`Shell:ScrubEnvironment` is forced to `true`), so provider keys set as app settings are not inherited.
- The startup log says `Shell: ABILITATA` and lists the shells found on the machine.

Know the limits before turning it on: a shell is not a sandbox. It starts in the conversation's workspace but can leave it, and it can read
`config.json` (keys, `Portal:PasswordKey`) and other users' conversations on the same disk. A prompt hidden in an attachment can make Ralf *ask*
for a harmful command; the card is what stops it, so read it. On Azure App Service, WSL does not exist and the sandbox restricts what a process can
do: enable it on a machine you own, not on a shared host.

## Logs and troubleshooting

Everything is logged to the console **and** to `portal.log` files (rotated at 1 MB to `portal.log.1`), so a deployment that
does not start leaves a trace even if the console is not captured:

| Where | When |
|---|---|
| `$HOME/LogFiles/portal.log` | On App Service (the folder exists there). Browse it in Kudu (`https://<app>.scm.azurewebsites.net` → Bash/Debug console → `LogFiles`) or download it. |
| `<Portal:Home>/logs/portal.log` | As soon as the home folder is found (e.g. `/storage/logs/portal.log`). |
| `Portal__LogPath` | Optional extra folder of your choice. |
| system temp | Only if none of the above can be written. |

At startup the log states the runtime (.NET version, OS), the environment, the URLs/ports Azure assigned, the raw
`Portal__Home` value, and whether `config.json`, `portal.users.json` and `data/` are present and writable, how many users are
configured and which provider keys exist. **Values are never logged**: only "present/absent" and lengths. Exceptions that stop
the process (`[FTL]`) are written in full before it exits. Also logged: logins (success/failure with user name and address) and
the application's own `ILogger` output at the levels set in `Logging:LogLevel`.

`GET /healthz` (anonymous) answers `{"status":"ok","config":true,"users":true,"data":true}`: use it as the App Service
"Health check" path and as a quick "is it up and does it see its files" test. It never returns paths or values.

Typical causes of "does not start":
- `Portal__Home` missing or pointing at a mount that is not there: the first `[FTL]` line says so.
- The App Service runtime stack is older than .NET 11: the runtime line shows what is actually running.
- Requests rejected with 400 "Invalid Hostname": `AllowedHosts` (default `*`) was restricted to other host names; the rejection is logged by `HostFiltering`.
- Login form returns 400 after a restart: the antiforgery/cookie keys were not persisted. They are kept in `<Portal:Home>/keys`
  (readable by whoever can read the home folder: protect it like `config.json`).

## Users and passwords

The portal has exactly four users: `marco`, `paola`, `matteo`, `francesca`. Their passwords are not stored anywhere: each is
derived (HMAC-SHA256) from one shared key, `Portal:PasswordKey` in `config.json`, and the user name. The password is
20 symbols in groups of five (e.g. `K7QMD-4XW2R-NHT9P-ZC3FA`) and can be recreated at any time from the key alone.
`portal.users.json` only holds the hashes used by the login check.

```
dotnet RalfAI.PortalApp.dll --init-passwords [--new-key] [--home <folder>]   # create the key if missing, write the 4 users, print the passwords
dotnet RalfAI.PortalApp.dll --show-password <user> [--home <folder>]        # recreate one user's password
```

Without `--home` the commands use `Portal__Home`. `--init-passwords` keeps an existing key (same passwords); `--new-key`
changes all four passwords at once. Whoever can read `config.json` can derive every password: protect it like the
provider keys it already contains. User names are case-sensitive; login is rate limited (5 attempts per minute per address).

## Tests

`dotnet test src/RalfAI.PortalApp.Tests/RalfAI.PortalApp.Tests` (xunit + bUnit): store isolation, path confinement,
uploads, password check and derivation, Markdown sanitising and inline images, rename, home resolution.

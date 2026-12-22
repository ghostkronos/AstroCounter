# AstroCounter and Stellarium

**Language / Dil:** **English** | [Türkçe](stellarium.tr.md)

[Stellarium](https://stellarium.org/) is a free planetarium program. When the two are connected, your sky map and Stellarium look at the same place: move one and the other follows. The map also takes over how Stellarium holds the sky (which way is up). When the connection ends, north is up again.

## Automatic

1. Install Stellarium from [stellarium.org](https://stellarium.org/). Open it once and close it, so that it writes its settings file.
2. In AstroCounter open **My sky**, then **Layers**, and press **Connect to Stellarium**.

The app switches on Stellarium's own Remote Control plugin and starts Stellarium. This is all it changes in `%APPDATA%\Stellarium\config.ini`:

```ini
[plugins_load_at_startup]
RemoteControl = true

[RemoteControl]
autostart = true
```

A copy of the file as it was is kept beside it as `config.ini.astrocounter-yedek`. If Stellarium is already open without the plugin, the app does not touch the file, because Stellarium would write over it; close Stellarium and press the button again.

## By hand

Use this if the button does not work, or if you prefer to change Stellarium yourself. The names are those of the English version of Stellarium.

1. Open Stellarium and press **F2** (Configuration window).
2. Go to the **Plugins** tab and choose **Remote Control** in the list.
3. Tick **Load at startup**. Without this the plugin is gone again the next time.
4. **Close Stellarium and open it again.** The plugin is only loaded when Stellarium starts.
5. Go back to **F2, Plugins, Remote Control** and press **configure**.
6. Tick **Server enabled**, and also **Enable automatically on startup**, so that you do not have to do this each time.
7. Leave the port at **8090** and leave the password switched off.
8. Save the settings if the window offers it. In AstroCounter press **Connect to Stellarium**.

To check the plugin without AstroCounter, open <http://localhost:8090> in your browser while Stellarium is running. A page with Stellarium's controls should appear.

## When it does not connect

| What happens | What to do |
|---|---|
| The page at `localhost:8090` does not open | The plugin is not loaded or its server is off: steps 3 to 6 |
| It worked, but not after a restart | **Load at startup** or **Enable automatically on startup** is not ticked |
| Another program uses port 8090 | Choose another port in the plugin's window; AstroCounter reads it from Stellarium's settings |
| A password is set | Switch it off in the plugin's window; AstroCounter cannot enter one |
| Stellarium is not found | It is in an unusual folder: open it yourself, then press the button |
| Windows asks about the firewall | Both programs are on the same computer, so access from other networks is not needed |

## To undo it

Untick **Load at startup** in Stellarium, or close Stellarium and put `config.ini.astrocounter-yedek` back in place of `config.ini`.

## Licence and name

AstroCounter is a separate program. It contains no code of Stellarium and does not come with it; it talks to it over HTTP through the documented [Remote Control interface](https://stellarium.org/doc/head/remoteControlDoc.html). Stellarium is free software under the GNU GPL, version 2 or later. The Free Software Foundation describes programs that talk over [sockets](https://www.gnu.org/licenses/gpl-faq.html#MereAggregation) as normally being separate programs.

Stellarium is a trademark of its owner and is named here only to say what AstroCounter works with. AstroCounter is not affiliated with or endorsed by the Stellarium project.

# JellySuggest

Netflix-style title suggestions for Jellyfin's search. As you type, a **More to explore** row shows the titles you
probably mean, and it forgives typos:

| You type | You get |
|---|---|
| `glaa` | Gladiator, Gladiator II, Gladiators… |
| `matrx` | The Matrix, Matrix… |
| `oppenhaimer` | Oppenheimer… |
| `tronok` | Trónok harca (with Hungarian titles turned on) |

Clicking a suggestion puts that title in the search box, so Jellyfin searches for the correctly spelled title. Plugins
that search Seerr from Jellyfin's search page, such as [Jellyfin Enhanced](https://github.com/n00bcodr/Jellyfin-Enhanced),
get the right spelling too, which matters because Seerr's search (TMDB) doesn't forgive typos.

Suggestions come from TMDB (every movie and series above a popularity threshold, about 340,000 by default) and your
own library. Titles you own come first and have a small dot.

Requires **Jellyfin 12**. The suggestion row appears in the web client (browser, desktop app); TV apps that don't use
Jellyfin's web client won't show it.

## Install

1. Dashboard → Plugins → Repositories → **+**, URL:
   `https://raw.githubusercontent.com/mcbulazs/jellysuggest/main/manifest.json`
2. Catalog → **JellySuggest** → Install, then restart Jellyfin.
3. Optional but recommended: Dashboard → **JellySuggest** → paste a free
   [TMDB API key](https://www.themoviedb.org/settings/api) (v3 key or v4 read access token), set the title languages
   (e.g. `en,hu`), Save, then run Dashboard → Scheduled Tasks → **Refresh suggestion titles**.

The first start downloads TMDB's title lists (about 30 MB, under a minute). With an API key, the most popular titles
(30,000 by default) also get their English and other-language names. The first run takes about 15–20 minutes in the
background; after that only new titles are fetched. The lists refresh every day.

## Settings

| Setting | Default | What it does |
|---|---|---|
| Show suggestions | on | Turns the suggestion row off without uninstalling. |
| TMDB API key | empty | Enables English and other-language titles for titles you don't own. Without it, they're found by their original title only. |
| Title languages | `en,hu` | Languages to fetch titles in; the first is the preferred label. |
| Translate the most popular | 30000 | How many titles get translated names. |
| Minimum TMDB popularity | 0.5 | Leaves out obscure titles. 1 keeps about 150,000 and uses less memory. |
| Suggestions shown | 10 | Size of the row. |
| Letters before suggesting | 2 | Minimum letters typed. |

## How it works

- **Matching:** each word you type matches the start of a word in a title, in any order. Typos are allowed by word length:
  none up to 3 letters, one from 4, two from 8 (missing, extra, wrong or swapped letters). The first letter has to be right.
  Accents and punctuation don't matter.
- **Ranking:** titles in your library, then popularity (ranked within movies and within series, since TMDB scores series
  much higher), fewer typos, titles starting with what you typed ("The" and similar don't count), and whole words.
- **Per user:** "in your library" only counts titles the signed-in user can open; titles only known from libraries they
  can't open are never suggested to them.
- **Where it runs:** entirely inside Jellyfin. The index lives in memory (about 150 MB with the defaults), with a copy on
  disk in Jellyfin's data folder (`data/jellysuggest`) so restarts don't need the internet. The search endpoint
  (`/JellySuggest/suggest`) needs a signed-in Jellyfin user.
- **The browser part:** the plugin adds one `<script>` tag to Jellyfin's web page as it's served (nothing on disk is
  changed), the same way Jellyfin Enhanced does; the two work side by side.

This product uses the TMDB API but is not endorsed or certified by TMDB.

## Development

Everything builds and runs in Docker:

```bash
docker compose run --rm test       # unit tests
docker compose run --rm package    # plugin zip + MD5 in ./dist
```

`dev/` has a throwaway Jellyfin 12 and a headless browser for trying changes: see [dev/README.md](dev/README.md).

Releases: bump `<AssemblyVersion>` in the `.csproj`, commit, and push an annotated tag `v<version>` whose message is the
changelog. The release workflow builds, tests, publishes the zip and adds it to `manifest.json`.

## License

MIT

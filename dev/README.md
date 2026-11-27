# Local test setup

A throwaway Jellyfin 12 on <http://127.0.0.1:18096> with test user `dev` / `devpass`, plus a headless browser.
Nothing here is used in production.

```bash
cd dev
docker compose up -d jellyfin      # first run: finish the setup wizard, user dev / devpass
./deploy.sh                        # build the plugin, copy it into this Jellyfin, restart
./query.sh glaa matrx "lord of"    # print suggestions from the API (* = in the library)
docker compose run --rm browser glaa                            # type "glaa", screenshot, click the first chip
SCRIPT=settings.mjs docker compose run --rm browser             # screenshot the settings page
```

Screenshots land in `dev/out/`. Put empty files like `media/Gladiator (2000)/Gladiator (2000).mkv` in `dev/media/`
and add a Movies library at `/data/movies` to test library titles.

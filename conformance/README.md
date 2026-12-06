# OpenID conformance tests

A small server and a script that run the official OpenID conformance suite against `AuthWay.Server`. Everything stays on this computer. The passwords in `Program.cs` are public, so never use this server for anything else.

1. Get the suite: clone `https://gitlab.com/openid/conformance-suite`, tag `release-v5.3.5`, and start it with `IMAGE_TAG=release-v5.3.5 docker compose -f docker-compose-prebuilt.yml up -d`.
2. Make a certificate for the server: `openssl req -x509 -newkey rsa:2048 -nodes -days 30 -subj /CN=host.docker.internal -addext subjectAltName=DNS:host.docker.internal -keyout op.key -out op.crt`.
3. Make an empty PostgreSQL database.
4. Start the server with the environment variables `Cert`, `Key`, `ConnectionStrings__Db` and `BackChannel`: `dotnet run`.
5. Run `npm install playwright` once, then `node run.mjs config`, `basic`, `formpost`, `logout` or `backchannel`. A second argument runs only the tests with that text in their name.

`BackChannel` is `true` for the `backchannel` plan and `false` for the others. Delete the rows of `ServerSessions` and `ServerLogouts` before `backchannel`, as sessions of earlier runs would be ended too.

Results go to `results/`. `REVIEW` means that a person has to look at a screenshot.

## Known results (2026-12-03)

No test fails, except for one in `formpost`: the request object test puts `response_mode` only inside the request object. AuthWay does not read request objects, so it refuses with a redirect and not with a form.

Known warnings: the metadata has `authway_permissions_endpoint`; the ID token has `oi_tkn_id`, `oi_au_id` and the email; the test user has no name; there is no `acr`.

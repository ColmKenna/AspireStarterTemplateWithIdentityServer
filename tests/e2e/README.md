# End-to-end tests

Browser tests that drive the running app, for example sign-in and the `/Admin` console, through the
AppHost. There are none yet.

Put each suite in its own project here, for example
`tests/e2e/IdentityServerProject.Admin.EndToEndTests`, and add it to the `/tests/e2e/` folder in `Sales.slnx`.

Tests that only need the app in process belong in `tests/integration`. Tests that need neither a web
host nor a database server belong in `tests/unit`.

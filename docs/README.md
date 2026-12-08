# Docs

Start here:

- [reference](reference.md): what Linkbase contains, feature by feature, in the style of a manual: synopsis, description, limits, what isn't built.
- [requirements](requirements.md): the same ground as formal, numbered, testable requirements, for tracing a change or a test back to something agreed. It describes the app as built and is updated with every change; `RequirementsDocTests` checks its structure and its page list.
- The **user guide** is in the app, under Guide in the rail (`/guide`), written for the people using it.

New to .NET, Blazor or EF Core? [learning](learning.md) lists what to read.

Current:

- [architecture](architecture.md): the container diagram and external interfaces, where things live, how a request and a change reach the data, the read API and change events, and where access control lives.
- [models](models.md): what a model is, model files, configuring and switching models, climbing in the generic store.
- [operations](operations.md): backing up, restoring and rebuilding the database, configuration, secrets.
- [refresh sources](refresh-sources.md): fetching a field from an outside system, by configuration or by code.
- [postgres](postgres.md): getting into the databases and querying them by hand.
- [schema](schema.md): the tables, views and conventions.
- [migrations](migrations.md): changing the schema as a team, and applying the changes.
- [performance](performance.md): the large Swiss rail sample and how queries are checked against it.
- [test coverage](test-coverage.md): how much of the app the tests ran when last measured, and what they did not.
- [security audit](security-audit-nist.md): a review against NIST publications on 9 December 2026, with its open findings. A snapshot, not kept up to date.
- [deploy/](../deploy/README.md): running the image on Kubernetes, OpenShift or Docker.

Plans and designs from building the app are kept in [history/](history/). They record why something was decided, and are not
how to use or run anything: they are not kept up to date, and each says at the top where the current account is. Where one
disagrees with the pages above, the pages above are right. The one still leaned on is
[security-design](history/security-design.md), for the reasoning behind row security.

[changed-files-vs-remote](changed-files-vs-remote.md) is a temporary aid for reviewing what has changed since the live version.

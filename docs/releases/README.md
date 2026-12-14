# Release notes

`docs/releases/v<version>.md` is the body of the GitHub release (the build
workflow publishes it with `--notes-file`), and the app's updater shows it
in Settings › Updates.

Mark each language's part with an HTML comment on its own line, which
GitHub doesn't show: `<!-- en -->`, `<!-- pt-BR -->`, and `<!-- all -->`
for what both share (downloads, checksums). The updater then shows only
the parts in the app's language plus the shared ones. Notes with no marks,
or none in the app's language, are shown whole.

```markdown
<!-- en -->
One line on what this release is about.

### What's new

- ...

<!-- pt-BR -->
Uma linha sobre esta versão.

### Novidades

- ...

<!-- all -->
### Downloads

- `Redline-x.y.z-setup.exe`: installer / instalador
- `SHA256SUMS.txt`: checksum / soma de verificação
```

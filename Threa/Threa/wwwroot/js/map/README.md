# Battle map scripts

- `threa-map.js`: Threa's map canvas module (design/BATTLE_MAP.md "Client"), loaded by
  `MapView.razor` with `import()`. No build step: edit it as it is.
- `pixi-8.23.0.min.mjs`: [PixiJS](https://pixijs.com) **v8.23.0**, MIT licensed (the license header
  is at the top of the file), vendored unchanged: `dist/pixi.min.mjs` from `npm pack pixi.js@8.23.0`
  (SHA-256 `80c1bfa29b207c611b66551f92de5b368b7c0e457b835682907dec274af21bd9`). Its last line names
  a source map that isn't vendored; browsers only ask for it with the developer tools open.

To upgrade PixiJS, `npm pack pixi.js@<version>` in a scratch folder outside the repo, copy
`package/dist/pixi.min.mjs` here as `pixi-<version>.min.mjs` (the version in the name keeps browsers
from using a cached old copy), change the import at the top of `threa-map.js`, delete the old file,
and update this note.

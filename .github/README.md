# Tentacle for Unity

The Tentacle package for Unity 2020.3 and later, as each release ships it on https://www.tentacle.live/download. The package's own `README.md` says how to use it.

Every version is a tag, `v<version>`; this one is `v1.3.0`. `main` is the newest stable version, and `all-releases` holds every version in the order they were published.

## Install this version

Open the Package Manager window, choose to add a package from a git URL in its + menu, and enter the URL with the version's tag after `#`:

```
https://github.com/eldritch-one/tentacle-unity.git#v1.3.0
```

or add it to the `dependencies` in your project's `Packages/manifest.json`:

```json
"com.eldritchone.tentacle": "https://github.com/eldritch-one/tentacle-unity.git#v1.3.0"
```

Unity needs git on the PATH. Without a tag it installs `main`, the newest stable version, and stays on that commit until you update the package.

## Switch version, or go back

Put the tag of the version you want after `#` in `Packages/manifest.json`, or add the package again by git URL with that tag; going back to an earlier version is the same. Unity fetches that version and records its commit in `Packages/packages-lock.json`. Commit both files, so everyone on the project gets the same version.

## Licenses

The package's license is in `LICENSE.md`, and the Tentacle core library it carries is under the Tentacle Core License, in `TENTACLE-CORE-LICENSE.md` beside that library.

## Help

Questions or problems: ask in the Tentacle Discord, https://discord.gg/7tNBPaAR4z, or write to support@tentacle.live. This repository holds released versions only, so it takes no issues or pull requests.

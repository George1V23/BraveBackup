# Profiles may omit categories they do not have

Applies to every archive version (1–8); the version numbers and the encryption envelope do not change.

`manifest.RequiredCapabilities` lists the categories the backup was asked to include. Until now every profile had to carry
every one of them. A profile may now carry any non-empty subset: each category it carries must still be listed in the
capabilities, have the version that archive version requires, appear once, and validate as before.

**Why.** The ALL INSTALLATIONS → Backup page selects installations as a whole and lets the user tick any category found in at
least one of them. A category is then captured only for the profiles that have it, and a profile with none of the selected
data is left out (an installation left with no profiles is left out too; nothing at all to back up is an error,
`nothing-to-back-up`). Single-installation backups are unchanged: there every selected category is required in every selected profile.

**Compatibility.** Archives written before this change stay valid. An application version older than this change rejects an
archive in which a profile omits a category (it fails validation safely; nothing is read or restored). Restore already handles a
profile without a category: that category is simply not offered for it.

# Field-test documents (tester guide and role cards)

Builds the documents for testing the live site with its test set (D-112, `create-test-set`):

- `TOP4-test-rehberi-set1` … `set5` (.html/.pdf): a Turkish guide per tester set; one tester walks the whole chain alone and signs in as each role in turn. Each file shows only its own set's beekeeper, consumer and codes.
- `TOP4-rol-kartlari-set6` (.html/.pdf): one A4 role card per person for a field session with set 6, plus an organizer page for the owner.
- `TOP4-test-rehberi-set1-onizleme` and `TOP4-rol-kartlari-set6-onizleme` (.html/.pdf): the same documents with every password replaced by `••••••`.
- `TOP4-ornek-laboratuvar-raporu.pdf`: a one-page TEST report to upload in the lab step (testers must never upload the guide PDF, which holds passwords).

## Run

```
node tools/tester-guide/build.mjs --in <Downloads> --out <Downloads\TOP4-saha-testi>
```

`--in` is the folder with the files that `create-test-set` wrote: `test-set-logins.csv`, `test-set-logins.txt` and `test-set-sets.csv`. Options: `--guides 1-5` (sets that get a guide), `--cards 6` (the set of the role cards), `--no-pdf` (HTML only). PDFs are printed with headless Chrome through the playwright-core of `docs/manual/capture` (run `npm install` there once).

## Rules

- The inputs and the output hold live passwords. The script never prints them; it only writes them into the documents in `--out`. Keep that folder out of the repository and share it only with the testers. Share the `-onizleme` files when a document has to be reviewed by someone else.
- The platform administrator's account (`selin.aydin`) is never put into a document; steps that would need it say that the organizers do it.
- The only things read from `test-set-logins.txt` are its URLs (live address, test inbox, the finished batch's Honey Story).
- The templates and `content.mjs` hold no real data. Suggested values come from `docs/partner-test/values.json`, with the chestnut values of the test set's own history (`TestSetCast.json`).
- Screen and button names follow `Resources/SharedResource.tr.resx` and the views of the release; the step order follows `tools/live-like/walk.mjs`. Check them again when those change.

## Files

- `build.mjs`: reads the inputs, renders every document, prints the PDFs.
- `content.mjs`: the Turkish text of the guide and the role cards.
- `templates/`: page shells (`guide.html`, `cards.html`, `lab-report.html`).
- `assets/`: styles and the guide's script (copy buttons, progress, lot number, accounts drawer).

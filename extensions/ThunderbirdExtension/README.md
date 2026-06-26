# ChatGPT Client Launcher - Thunderbird Extension

## Installation

1. Open Thunderbird
2. Go to `Tools` → `Add-ons and Themes` → `Settings` (gear icon) → `Debug Add-ons`
3. Click `Load Temporary Add-on...`
4. Select `manifest.json` from this directory

## Files Required

- manifest.json (required)
- background.js (required)
- icon.png (required)
- options.html (optional, for settings)
- options.js (optional, for settings)

## Troubleshooting

If you get "corrupt" error:
1. Ensure all files listed in manifest.json exist
2. Check that icon.png is a valid PNG image (not empty)
3. Verify manifest.json is valid JSON
4. Make sure all file paths in manifest.json are correct


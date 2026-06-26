# Installation Instructions

## Method 1: Load Temporary Add-on (Recommended for Development)

1. Open Thunderbird
2. Press `Ctrl+Shift+A` to open Add-ons Manager
3. Click the **gear icon** (⚙️) in the top right
4. Select **"Debug Add-ons"**
5. Click **"Load Temporary Add-on..."**
6. Navigate to `D:\Chatgpt.net\ThunderbirdExtension\`
7. Select **`manifest.json`**
8. The extension will load and you'll see it in the list

**Note:** Temporary add-ons are removed when Thunderbird restarts. You'll need to reload it each time.

## Method 2: Install as XPI Package (Permanent Installation)

1. Run the packaging script:
   ```powershell
   cd D:\Chatgpt.net\ThunderbirdExtension
   powershell.exe -ExecutionPolicy Bypass -File package-extension.ps1
   ```

2. This will create `ChatGPTClientLauncher.xpi` in the extension directory

3. In Thunderbird:
   - Press `Ctrl+Shift+A` to open Add-ons Manager
   - Click the **gear icon** (⚙️)
   - Select **"Install Add-on From File..."**
   - Select `ChatGPTClientLauncher.xpi`
   - Click **"Add"** when prompted

## Troubleshooting

### "Invalid XPI" or "Corrupt" Error

- Make sure you're using **Method 1** (Load Temporary Add-on) for development
- If using Method 2, ensure the XPI file was created successfully
- Check that all required files exist:
  - `manifest.json`
  - `background.js`
  - `icon.png`

### Extension Not Working

1. Check the Browser Console:
   - Press `Ctrl+Shift+I` in Thunderbird
   - Look for errors in the Console tab

2. Verify the service is running:
   - Check that `ChatGPTClientLauncherService` is running
   - Test the health endpoint: `http://localhost:5000/api/ChatGPT/health`

3. Check extension settings:
   - Right-click the extension → Options
   - Verify Service URL: `http://127.0.0.1`
   - Verify Service Port: `5000`
   - Click "Test Service Connection"

## Configuration

After installation, you can configure the extension:

1. Right-click the extension in Add-ons Manager
2. Select **"Options"**
3. Configure:
   - **Service URL**: `http://127.0.0.1` (default)
   - **Service Port**: `5000` (default)
4. Click **"Save Settings"**

The extension will auto-detect the service port if it's running on the default port.


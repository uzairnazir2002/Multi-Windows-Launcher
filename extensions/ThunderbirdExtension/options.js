// options.js - Options page script for Thunderbird extension

const DEFAULT_SERVICE_URL = "http://127.0.0.1";
const DEFAULT_SERVICE_PORT = 5000;
const SERVICE_HEALTH_ENDPOINT = "/api/ChatGPT/health";

// Auto-detect service port by trying common ports
async function autoDetectServicePort() {
  const serviceUrl = document.getElementById('serviceUrl').value || DEFAULT_SERVICE_URL;
  const commonPorts = [
    DEFAULT_SERVICE_PORT,  // Try default first (5000)
    5001, 5002, 5003, 5004, 5005
  ];
  
  console.log('Auto-detecting service port...');
  
  // Try ports in parallel batches for faster detection
  const batchSize = 3;
  for (let i = 0; i < commonPorts.length; i += batchSize) {
    const batch = commonPorts.slice(i, i + batchSize);
    const promises = batch.map(port => {
      return fetch(`${serviceUrl}:${port}${SERVICE_HEALTH_ENDPOINT}`, {
        method: 'GET',
        cache: 'no-cache',
        signal: AbortSignal.timeout(500) // 500ms timeout per port
      }).then(response => {
        if (response.ok) {
          return response.json().then(data => {
            if (data.status === 'healthy') {
              return port;
            }
            return null;
          });
        }
        return null;
      }).catch(() => null);
    });
    
    const results = await Promise.all(promises);
    const foundPort = results.find(port => port !== null);
    
    if (foundPort) {
      console.log(`Service found on port ${foundPort}`);
      return foundPort;
    }
  }
  
  console.log('Service port auto-detection failed - no service found on common ports');
  return null;
}

// Auto-configure from service
async function autoConfigureFromService() {
  showStatus('Auto-configuring from service...', 'info');
  
  const serviceUrl = document.getElementById('serviceUrl').value || DEFAULT_SERVICE_URL;
  let servicePort = parseInt(document.getElementById('servicePort').value) || DEFAULT_SERVICE_PORT;
  
  // Try to auto-detect port if not set or using default
  if (!servicePort || servicePort === DEFAULT_SERVICE_PORT) {
    const detectedPort = await autoDetectServicePort();
    if (detectedPort) {
      servicePort = detectedPort;
      document.getElementById('servicePort').value = servicePort;
      console.log(`Auto-detected service port: ${servicePort}`);
    }
  }
  
  // Try to check service health
  try {
    const url = `${serviceUrl}:${servicePort}${SERVICE_HEALTH_ENDPOINT}`;
    const response = await fetch(url, {
      method: 'GET',
      cache: 'no-cache'
    });
    
    if (response.ok) {
      const data = await response.json();
      if (data.status === 'healthy') {
        showStatus('Auto-configuration successful! Service is running.', 'success');
        return true;
      } else {
        showStatus('Auto-configuration failed: Service did not respond correctly.', 'error');
        return false;
      }
    } else {
      showStatus('Auto-configuration failed: Service did not respond correctly.', 'error');
      return false;
    }
  } catch (error) {
    showStatus(`Auto-configuration failed: ${error.message}`, 'error');
    return false;
  }
}

// Load settings from storage
async function loadSettings() {
  try {
    const settings = await browser.storage.local.get([
      'serviceUrl',
      'servicePort'
    ]);
    
    document.getElementById('serviceUrl').value = settings.serviceUrl || DEFAULT_SERVICE_URL;
    document.getElementById('servicePort').value = settings.servicePort || DEFAULT_SERVICE_PORT;
    
    console.log('Settings loaded:', settings);
    
    // Auto-configure if port is not set or using default
    if (!settings.servicePort || settings.servicePort === DEFAULT_SERVICE_PORT) {
      console.log('Port not set, attempting auto-configuration...');
      // Auto-configure in background (don't block UI)
      autoConfigureFromService().catch(err => {
        console.warn('Auto-configuration failed:', err);
      });
    }
  } catch (error) {
    console.error('Error loading settings:', error);
    // Use defaults if loading fails
    document.getElementById('serviceUrl').value = DEFAULT_SERVICE_URL;
    document.getElementById('servicePort').value = DEFAULT_SERVICE_PORT;
    
    // Try auto-configuration
    autoConfigureFromService().catch(err => {
      console.warn('Auto-configuration failed:', err);
    });
  }
}

// Save settings to storage
async function saveSettings() {
  try {
    const serviceUrl = document.getElementById('serviceUrl').value.trim() || DEFAULT_SERVICE_URL;
    const servicePort = parseInt(document.getElementById('servicePort').value) || DEFAULT_SERVICE_PORT;
    
    const settingsToSave = {
      serviceUrl: serviceUrl,
      servicePort: servicePort
    };
    
    await browser.storage.local.set(settingsToSave);
    
    // Verify the save worked
    const saved = await browser.storage.local.get(['serviceUrl', 'servicePort']);
    if (saved.serviceUrl === serviceUrl && saved.servicePort === servicePort) {
      showStatus('Settings saved successfully!', 'success');
    } else {
      showStatus('Settings may not have saved correctly. Please try again.', 'error');
    }
  } catch (error) {
    console.error('Error saving settings:', error);
    showStatus(`Error saving settings: ${error.message}`, 'error');
  }
}

// Test service connection
async function testService() {
  const serviceUrl = document.getElementById('serviceUrl').value.trim() || DEFAULT_SERVICE_URL;
  const servicePort = parseInt(document.getElementById('servicePort').value) || DEFAULT_SERVICE_PORT;
  
  showStatus('Testing service connection...', 'info');
  
  try {
    const url = `${serviceUrl}:${servicePort}${SERVICE_HEALTH_ENDPOINT}`;
    const response = await fetch(url, {
      method: 'GET',
      cache: 'no-cache'
    });
    
    if (response.ok) {
      const data = await response.json();
      if (data.status === 'healthy') {
        showStatus('Service connection successful!', 'success');
      } else {
        showStatus('Service responded but with unexpected content.', 'error');
      }
    } else {
      showStatus(`Service connection failed: ${response.status} ${response.statusText}`, 'error');
    }
  } catch (error) {
    showStatus(`Service connection error: ${error.message}`, 'error');
  }
}

// Show status message
function showStatus(message, type) {
  const statusDiv = document.getElementById('status');
  statusDiv.textContent = message;
  statusDiv.className = `status ${type}`;
  statusDiv.style.display = 'block';
  
  // Auto-hide after 5 seconds for success messages
  if (type === 'success') {
    setTimeout(() => {
      statusDiv.style.display = 'none';
    }, 5000);
  }
}

// Event listeners
document.getElementById('optionsForm').addEventListener('submit', async (e) => {
  e.preventDefault();
  await saveSettings();
});

document.getElementById('autoConfigButton').addEventListener('click', async () => {
  await autoConfigureFromService();
  // Auto-save after auto-configuration
  await saveSettings();
});

document.getElementById('testButton').addEventListener('click', testService);

// Load settings on page load
loadSettings();


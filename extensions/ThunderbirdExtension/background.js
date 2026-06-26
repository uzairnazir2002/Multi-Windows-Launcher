// background.js - Thunderbird MailExtension background script
// Handles "Open in CRM" button clicks and communicates with .NET service

const DEFAULT_SERVICE_URL = "http://127.0.0.1";
const DEFAULT_SERVICE_PORT = 5000;
const SERVICE_HEALTH_ENDPOINT = "/api/ChatGPT/health";
const SERVICE_OPEN_ENDPOINT = "/api/ChatGPT/open";

let servicePort = DEFAULT_SERVICE_PORT;
let serviceUrl = DEFAULT_SERVICE_URL;

// Load settings from storage
async function loadSettings() {
  const settings = await browser.storage.local.get([
    'serviceUrl',
    'servicePort'
  ]);
  
  serviceUrl = settings.serviceUrl || DEFAULT_SERVICE_URL;
  servicePort = settings.servicePort || DEFAULT_SERVICE_PORT;
}

// Save settings to storage
async function saveSettings() {
  await browser.storage.local.set({
    serviceUrl: serviceUrl,
    servicePort: servicePort
  });
}

// Check if service is available
async function checkServiceHealth() {
  try {
        const url = `${serviceUrl}:${servicePort}${SERVICE_HEALTH_ENDPOINT}`;
        console.log('Checking service health at:', url);
    
        // Add timeout to prevent hanging
        const controller = new AbortController();
        const timeoutId = setTimeout(() => controller.abort(), 5000); // 5 second timeout
    
    try {
      const response = await fetch(url, {
        method: 'GET',
        cache: 'no-cache',
        signal: controller.signal
      });
      
      clearTimeout(timeoutId);
      
      if (response.ok) {
        const data = await response.json();
        console.log('Service health check result:', data);
        return data.status === 'healthy';
      } else {
        console.error('Service health check failed with status:', response.status, response.statusText);
        return false;
      }
    } catch (fetchError) {
      clearTimeout(timeoutId);
      if (fetchError.name === 'AbortError') {
        console.error('Service health check timed out after 5 seconds');
      } else {
        console.error('Service health check failed:', fetchError.message);
      }
      return false;
    }
  } catch (error) {
    console.error('Service health check error:', error);
        return false;
  }
}

// Send email ID to service
async function sendEmailToService(emailId, debugMessage = null) {
  console.log('=== sendEmailToService called ===');
  console.log('  - emailId parameter:', emailId);
  console.log('  - debugMessage parameter:', debugMessage);
  console.log('  - debugMessage type:', typeof debugMessage);
  console.log('  - debugMessage === null:', debugMessage === null);
  console.log('  - debugMessage === undefined:', debugMessage === undefined);
  if (debugMessage) {
    console.log('  - debugMessage keys:', Object.keys(debugMessage));
  }
  
  await loadSettings();
  
  // First check if service is healthy
  const isHealthy = await checkServiceHealth();
  if (!isHealthy) {
        // Provide more detailed error message
        const errorMsg = `Service is not available at ${serviceUrl}:${servicePort}. ` +
      `Please ensure:\n` +
      `1. The ChatGPT Client Launcher service is installed and running\n` +
      `2. The service is listening on port ${servicePort}\n` +
      `3. Check service status: sc query ChatGPTClientLauncherService\n` +
      `4. Check service logs in Event Viewer or C:\\Tools\\ChatGPTClientLauncher`;
    console.error(errorMsg);
    throw new Error(errorMsg);
  }
  
  // Prepare request body with email ID and debug message
  // ALWAYS include debug message for debugging purposes
  const requestBody = {
    EmailId: emailId
  };
  
  // Always add DebugMessage explicitly - check for null/undefined, not falsy
  if (debugMessage !== null && debugMessage !== undefined) {
    requestBody.DebugMessage = debugMessage;
    console.log('✓ DebugMessage added to request body');
  } else {
    requestBody.DebugMessage = null;
    console.log('⚠ DebugMessage parameter was null/undefined');
  }
  
  console.log('Request body prepared:', JSON.stringify(requestBody, null, 2));
  console.log('DebugMessage in requestBody:', requestBody.DebugMessage !== null && requestBody.DebugMessage !== undefined ? 'Present' : 'Null/Undefined');
  console.log('DebugMessage type:', typeof requestBody.DebugMessage);
  
  // Send POST request with email ID and debug info
  const url = `${serviceUrl}:${servicePort}${SERVICE_OPEN_ENDPOINT}`;
  console.log('Sending request to:', url, 'with emailId:', emailId);
  
  const requestBodyJson = JSON.stringify(requestBody);
  console.log('Request body JSON (first 500 chars):', requestBodyJson.substring(0, 500));
  console.log('Request body size:', requestBodyJson.length, 'bytes');
  
  const response = await fetch(url, {
    method: 'POST',
    headers: {
      'Content-Type': 'application/json'
    },
    body: requestBodyJson,
    cache: 'no-cache'
  });
  
  console.log('Response status:', response.status, response.statusText);
  
  if (!response.ok) {
        let errorMessage = `Service request failed: ${response.status} ${response.statusText}`;
    try {
      const errorData = await response.json();
      errorMessage = `Service request failed: ${response.status} ${errorData.error || errorData.message || response.statusText}`;
      console.error('Service error details:', errorData);
    } catch (e) {
      const errorText = await response.text().catch(() => '');
      if (errorText) {
        errorMessage = `Service request failed: ${response.status} ${errorText}`;
        console.error('Service error text:', errorText);
      }
    }
    throw new Error(errorMessage);
  }
  
  const result = await response.json();
  console.log('Service response:', result);
  return result;
}

// Guard to prevent multiple simultaneous button clicks
let isProcessing = false;

// ===============================
// QUEUE SYSTEM (STRONG VERSION)
// ===============================

let emailQueue = [];
let isQueueRunning = false;
const QUEUE_DELAY_MS = 20000; // 20 seconds

function delay(ms) {
  return new Promise(resolve => setTimeout(resolve, ms));
}

function enqueueEmail(emailId, debugMessage) {
  emailQueue.push({ emailId, debugMessage });

  console.log("Queued:", emailId);
  console.log("Queue length:", emailQueue.length);

  browser.notifications.create({
    type: 'basic',
    iconUrl: 'icon.png',
    title: 'Open in CRM',
    message: `Queued ${emailId} (${emailQueue.length} in queue)`
  });

  startQueueProcessor();
}

function startQueueProcessor() {
  if (isQueueRunning) {
    console.log("Queue already running");
    return;
  }

  console.log("Starting queue processor...");
  isQueueRunning = true;

  processQueue().catch(err => {
    console.error("Queue crashed:", err);
    isQueueRunning = false;
  });
}

async function processQueue() {
  while (emailQueue.length > 0) {

    const item = emailQueue.shift();
    console.log("Processing:", item.emailId);

    try {
      await sendEmailToService(item.emailId, item.debugMessage);
      console.log("Opened:", item.emailId);
    } catch (err) {
      console.error("Failed:", item.emailId, err);
    }

    if (emailQueue.length > 0) {
      console.log("Waiting 20 seconds before next item...");
      await delay(QUEUE_DELAY_MS);
    }
  }

  console.log("Queue empty. Stopping processor.");
  isQueueRunning = false;
}
// Register message display action listener immediately (at top level, not in async function)
console.log('=== Registering messageDisplayAction.onClicked listener ===');
console.log('browser.messageDisplayAction available:', !!browser.messageDisplayAction);

try {
  if (browser.messageDisplayAction && browser.messageDisplayAction.onClicked) {
    browser.messageDisplayAction.onClicked.addListener(async (tab, info) => {
      // Prevent multiple simultaneous clicks
      if (isProcessing) {
        console.log('Already processing a request, ignoring click');
        return;
      }
      
      isProcessing = true;
      
      try {
        console.log('=== Open in CRM button clicked ===');
        console.log('Tab:', tab);
        console.log('Info:', info);
        
        // Reload settings first to ensure we have the latest values
        await loadSettings();
        console.log('Settings loaded:', { serviceUrl, servicePort });
        
        // Get the displayed message
        let message = null;
    
        // Check available APIs
        const apis = {
          messageDisplay: !!browser.messageDisplay,
          mailTabs: !!browser.mailTabs,
          messages: !!browser.messages,
          tabs: !!browser.tabs
        };
        console.log('Available APIs:', apis);
        
        // PRIMARY METHOD: messageDisplay.getDisplayedMessages
        if (browser.messageDisplay && browser.messageDisplay.getDisplayedMessages) {
      try {
        console.log('Trying messageDisplay.getDisplayedMessages with tab.id:', tab.id);
        const displayedMessages = await browser.messageDisplay.getDisplayedMessages(tab.id);
        console.log('getDisplayedMessages returned:', displayedMessages);
        if (displayedMessages && displayedMessages.messages && displayedMessages.messages.length > 0) {
          message = displayedMessages.messages[0];
          console.log('✓ SUCCESS - Message retrieved:', message.id);
        } else {
          console.log('✗ getDisplayedMessages returned no messages');
        }
      } catch (e) {
        console.error('✗ getDisplayedMessages ERROR:', e.message);
        console.error('Error details:', e);
      }
    }
    
        // FALLBACK: mailTabs.getSelectedMessages
        if (!message && browser.mailTabs && browser.mailTabs.getSelectedMessages) {
      try {
        console.log('Trying mailTabs.getSelectedMessages with tab.id:', tab.id);
        const result = await browser.mailTabs.getSelectedMessages(tab.id);
        console.log('getSelectedMessages result:', result);
        if (result && result.messages && result.messages.length > 0) {
          message = result.messages[0];
          console.log('✓ SUCCESS - Message from getSelectedMessages:', message.id);
        } else {
          console.log('✗ getSelectedMessages returned no messages');
        }
      } catch (e) {
        console.error('✗ getSelectedMessages ERROR:', e.message);
        console.error('Error details:', e);
      }
    }
    
        // FALLBACK: messages.list
        if (!message && browser.messages && browser.messages.list) {
      try {
        console.log('Trying messages.list with tab.id:', tab.id);
        const messages = await browser.messages.list(tab.id);
        console.log('messages.list returned:', messages);
        if (messages && Array.isArray(messages) && messages.length > 0) {
          message = messages[0];
          console.log('✓ SUCCESS - Message from messages.list:', message.id);
        } else {
          console.log('✗ messages.list returned empty or invalid result');
        }
      } catch (e) {
        console.error('✗ messages.list ERROR:', e.message);
        console.error('Error details:', e);
      }
    }
    
        if (!message) {
      console.error('=== ALL METHODS FAILED ===');
      console.error('Full tab object:', JSON.stringify(tab, null, 2));
      console.error('Full info object:', JSON.stringify(info, null, 2));
      
      const errorMsg = 'Could not access the displayed message.\n\nPlease:\n1. Open a message in message view (double-click to open)\n2. Check console (Ctrl+Shift+I) for details';
      browser.notifications.create({
        type: 'basic',
        iconUrl: 'icon.png',
        title: 'Open in CRM - Error',
        message: errorMsg
      });
      return;
    }
    
        console.log('Processing message:', message.id);
        console.log('Message object keys:', Object.keys(message));
        console.log('=== FULL MESSAGE OBJECT VALUES ===');
        console.log('message.id:', message.id);
        console.log('message.date:', message.date);
        console.log('message.author:', message.author);
        console.log('message.recipients:', message.recipients);
        console.log('message.ccList:', message.ccList);
        console.log('message.bccList:', message.bccList);
        console.log('message.subject:', message.subject);
        console.log('message.read:', message.read);
        console.log('message.new:', message.new);
        console.log('message.headersOnly:', message.headersOnly);
        console.log('message.flagged:', message.flagged);
        console.log('message.junk:', message.junk);
        console.log('message.junkScore:', message.junkScore);
        console.log('message.headerMessageId:', message.headerMessageId);
        console.log('message.size:', message.size);
        console.log('message.tags:', message.tags);
        console.log('message.external:', message.external);
        console.log('message.folder:', message.folder);
        
        // Try to access any 'from' property if it exists
        if (message.from) {
          console.log('message.from:', message.from);
        }
        
        // Log the entire message object as JSON for inspection
        try {
          console.log('=== FULL MESSAGE OBJECT (JSON) ===');
          console.log(JSON.stringify(message, null, 2));
        } catch (e) {
          console.log('Could not stringify message object:', e);
        }
    
        // Extract email ID from message - following reference code approach
        // PRIORITY 1: Try to extract from message HTML content (most reliable for displayed email)
        let emailId = null;
        
        try {
          // Try to get message body/HTML to extract email from DOM
          const fullMessage = await browser.messages.getFull(message.id);
          console.log('Got full message, checking for HTML content...');
          
          // Check if message has parts with HTML content
          if (fullMessage.parts && fullMessage.parts.length > 0) {
            for (const part of fullMessage.parts) {
              if (part.contentType && part.contentType.toLowerCase().includes('html')) {
                console.log('Found HTML part, extracting email from HTML...');
                const htmlContent = part.body || part.text || '';
                
                // Look for email in span with class "recipient-multi-line-address"
                const emailMatch = htmlContent.match(/<span[^>]*class="[^"]*recipient-multi-line-address[^"]*"[^>]*>([^<]+@[^<]+)<\/span>/i);
                if (emailMatch && emailMatch[1]) {
                  emailId = emailMatch[1].trim();
                  console.log('✓ Extracted email from HTML span.recipient-multi-line-address:', emailId);
                  break;
                }
                
                // Fallback: Look for any email pattern in the HTML
                const emailPattern = /([a-zA-Z0-9._%+-]+@[a-zA-Z0-9.-]+\.[a-zA-Z]{2,})/g;
                const emails = htmlContent.match(emailPattern);
                if (emails && emails.length > 0) {
                  // Filter out Message-IDs (they have long UUID patterns)
                  const messageIdPattern = /^[0-9a-f]{8,}-[0-9a-f]{4,}-[0-9a-f]{4,}-[0-9a-f]{4,}-[0-9a-f]{12,}@/i;
                  const validEmails = emails.filter(email => !messageIdPattern.test(email));
                  if (validEmails.length > 0) {
                    emailId = validEmails[0];
                    console.log('✓ Extracted email from HTML content:', emailId);
                    break;
                  }
                }
              }
            }
          }
        } catch (htmlError) {
          console.warn('Could not extract email from HTML content:', htmlError);
        }
        
        // PRIORITY 2: If HTML extraction failed, try envelope.from (most reliable from metadata)
        if (!emailId) {
          let sender = null;
          let fullMessage = null;
          
          try {
            // Try messages.getFull() - this might return message parts, not the full message
            fullMessage = await browser.messages.getFull(message.id);
            console.log('Full message object keys:', Object.keys(fullMessage));
            console.log('=== FULL MESSAGE OBJECT VALUES ===');
            console.log('fullMessage.contentType:', fullMessage.contentType);
            console.log('fullMessage.partName:', fullMessage.partName);
            console.log('fullMessage.size:', fullMessage.size);
            console.log('fullMessage.decryptionStatus:', fullMessage.decryptionStatus);
            console.log('fullMessage.headers:', fullMessage.headers);
            console.log('fullMessage.parts:', fullMessage.parts);
            
            // Log headers in detail
            if (fullMessage.headers) {
              console.log('=== FULL MESSAGE HEADERS ===');
              if (typeof fullMessage.headers.get === 'function') {
                // It's a Map-like object
                console.log('Headers is a Map-like object');
                const headerKeys = ['From', 'from', 'To', 'to', 'Subject', 'subject', 'Date', 'date', 'Message-ID', 'message-id', 'Reply-To', 'reply-to', 'Sender', 'sender'];
                for (const key of headerKeys) {
                  try {
                    const value = fullMessage.headers.get(key);
                    if (value !== undefined && value !== null) {
                      console.log(`fullMessage.headers.get('${key}'):`, value);
                    }
                  } catch (e) {
                    // Skip if can't get this header
                  }
                }
              } else {
                // It's a plain object
                console.log('Headers is a plain object');
                for (const key in fullMessage.headers) {
                  console.log(`fullMessage.headers['${key}']:`, fullMessage.headers[key]);
                }
              }
            }
            
            // Log parts in detail
            if (fullMessage.parts && Array.isArray(fullMessage.parts)) {
              console.log('=== FULL MESSAGE PARTS ===');
              console.log('Number of parts:', fullMessage.parts.length);
              fullMessage.parts.forEach((part, index) => {
                console.log(`Part ${index}:`, {
                  contentType: part.contentType,
                  partName: part.partName,
                  size: part.size,
                  hasBody: !!part.body,
                  bodyLength: part.body ? part.body.length : 0,
                  hasText: !!part.text,
                  textLength: part.text ? part.text.length : 0,
                  headers: part.headers
                });
                
                // Log part headers if they exist
                if (part.headers) {
                  console.log(`Part ${index} headers:`, part.headers);
                }
                
                // Log first 500 chars of body/text if HTML
                if (part.contentType && part.contentType.toLowerCase().includes('html')) {
                  const content = part.body || part.text || '';
                  console.log(`Part ${index} HTML preview (first 500 chars):`, content.substring(0, 500));
                }
              });
            }
            
            // Log the entire fullMessage object as JSON for inspection
            try {
              console.log('=== FULL MESSAGE OBJECT (JSON) ===');
              console.log(JSON.stringify(fullMessage, null, 2));
            } catch (e) {
              console.log('Could not stringify fullMessage object:', e);
            }
            
            // PRIORITY 1: envelope.from is the most reliable source for sender email
            if (fullMessage.envelope && fullMessage.envelope.from) {
              sender = fullMessage.envelope.from;
              console.log('✓ Found sender in envelope.from (PRIORITY):', sender);
            }
            
            // PRIORITY 2: Try different properties for sender email
            if (!sender) {
              sender = fullMessage.author || fullMessage.from;
              console.log('Found sender in fullMessage.author/from:', sender);
            }
              
              // PRIORITY 3: If still not found, try headers (headers is a plain object, not a Map)
              if (!sender && fullMessage.headers) {
                // Headers can be a plain object or a Map-like structure
                if (typeof fullMessage.headers.get === 'function') {
                  sender = fullMessage.headers.get('from') || fullMessage.headers.get('From');
                } else {
                  // Plain object - try lowercase and capitalized keys
                  sender = fullMessage.headers.from || fullMessage.headers.From || 
                           fullMessage.headers['from'] || fullMessage.headers['From'];
                }
                console.log('Found sender in headers:', sender);
              }
              
              // PRIORITY 4: If still not found and there are parts, check the first part
              if (!sender && fullMessage.parts && fullMessage.parts.length > 0) {
                const firstPart = fullMessage.parts[0];
                if (firstPart.headers) {
                  if (typeof firstPart.headers.get === 'function') {
                    sender = firstPart.headers.get('from') || firstPart.headers.get('From');
                  } else {
                    sender = firstPart.headers.from || firstPart.headers.From || 
                             firstPart.headers['from'] || firstPart.headers['From'];
                  }
                  console.log('Found sender in first part headers:', sender);
                }
              }
            } catch (getError) {
              console.error('Error getting full message:', getError);
              // Fallback to message object
              sender = message.author || message.from;
              console.log('Fallback: Using sender from message object:', sender);
            }
          
          // FALLBACK: If still not found, try messages.get() which might give us the message metadata
          if (!sender) {
            try {
              const messageData = await browser.messages.get(message.id);
              console.log('Message data from messages.get():', messageData);
              sender = messageData.author || messageData.from;
              if (!sender && messageData.envelope) {
                sender = messageData.envelope.from;
                console.log('Found sender in messageData.envelope.from:', sender);
              }
            } catch (getError) {
              console.error('Error getting message data:', getError);
            }
          }
          
          // FINAL FALLBACK: Try message object directly
          if (!sender) {
            sender = message.author || message.from;
            console.log('Final fallback: Using sender from message object:', sender);
          }
          
          console.log('Sender found:', sender);
          
          if (!sender) {
            const errorMsg = 'Could not find sender email in message.';
            console.error(errorMsg);
            console.error('Message object structure:', JSON.stringify(message, null, 2));
            browser.notifications.create({
              type: 'basic',
              iconUrl: 'icon.png',
              title: 'Open in CRM - Error',
              message: 'Could not extract sender email from message. Check console for details.'
            });
            return;
          }
          
          // Extract email from sender (format: "Name <email@domain.com>" or "email@domain.com")
          emailId = sender;
          
          // Handle if sender is an array
          if (Array.isArray(sender)) {
            sender = sender[0];
            emailId = sender;
          }
          
          // Convert to string if it's an object
          if (typeof sender === 'object' && sender !== null) {
            // Try common object properties
            if (sender.email) {
              emailId = sender.email;
            } else if (sender.name && sender.address) {
              emailId = sender.address;
            } else {
              emailId = String(sender);
            }
          } else {
            emailId = String(sender);
          }
          
          // Extract email address from string
          const emailMatch = emailId.match(/<([^>]+)>/);
          if (emailMatch) {
            emailId = emailMatch[1];
            console.log('Extracted email from angle brackets:', emailId);
          } else {
            // Check if it's already just an email
            const emailPattern = /^[^\s]+@[^\s]+\.[^\s]+$/;
            if (!emailPattern.test(emailId)) {
              // Try to extract email from the string
              const emailExtract = emailId.match(/([a-zA-Z0-9._%+-]+@[a-zA-Z0-9.-]+\.[a-zA-Z]{2,})/);
              if (emailExtract) {
                emailId = emailExtract[1];
                console.log('Extracted email from string:', emailId);
              } else {
                const errorMsg = `Could not extract email from sender: ${sender}`;
                console.error(errorMsg);
                browser.notifications.create({
                  type: 'basic',
                  iconUrl: 'icon.png',
                  title: 'Open in CRM - Error',
                  message: errorMsg
                });
                return;
              }
            } else {
              console.log('Sender is already an email address:', emailId);
            }
          }
        }
        
        // VALIDATION: Check if the extracted email looks like a Message-ID
        // Message-IDs typically have long UUID-like strings before the @ symbol
        // They often have patterns like: xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx@domain.com
        const messageIdPattern = /^[0-9a-f]{8,}-[0-9a-f]{4,}-[0-9a-f]{4,}-[0-9a-f]{4,}-[0-9a-f]{12,}@/i;
        if (messageIdPattern.test(emailId)) {
          console.error('WARNING: Extracted value looks like a Message-ID, not an email address:', emailId);
          console.error('This means sender extraction failed. Checking all available message properties...');
          
          // Try to get the actual sender from headers more aggressively
          try {
            const fullMessage = await browser.messages.getFull(message.id);
            console.log('Re-checking full message for sender...');
            console.log('fullMessage.author:', fullMessage.author);
            console.log('fullMessage.from:', fullMessage.from);
            console.log('fullMessage.envelope:', fullMessage.envelope);
            
            // Try envelope.from more aggressively
            if (fullMessage.envelope && fullMessage.envelope.from) {
              let envelopeFrom = fullMessage.envelope.from;
              console.log('Found envelope.from:', envelopeFrom);
              
              // Handle array
              if (Array.isArray(envelopeFrom)) {
                envelopeFrom = envelopeFrom[0];
              }
              
              // Handle object
              if (typeof envelopeFrom === 'object' && envelopeFrom !== null) {
                if (envelopeFrom.email) {
                  envelopeFrom = envelopeFrom.email;
                } else if (envelopeFrom.address) {
                  envelopeFrom = envelopeFrom.address;
                } else {
                  envelopeFrom = String(envelopeFrom);
                }
              } else {
                envelopeFrom = String(envelopeFrom);
              }
              
              // Extract email from envelope
              const envelopeEmailMatch = envelopeFrom.match(/<([^>]+)>/) || envelopeFrom.match(/([a-zA-Z0-9._%+-]+@[a-zA-Z0-9.-]+\.[a-zA-Z]{2,})/);
              if (envelopeEmailMatch && !messageIdPattern.test(envelopeEmailMatch[1])) {
                emailId = envelopeEmailMatch[1];
                console.log('✓ Successfully extracted email from envelope.from:', emailId);
              }
            }
            
            // If still looks like Message-ID, try headers more carefully
            if (messageIdPattern.test(emailId) && fullMessage.headers) {
              console.log('Still looks like Message-ID, checking headers more carefully...');
              let fromHeader = null;
              
              if (typeof fullMessage.headers.get === 'function') {
                fromHeader = fullMessage.headers.get('from') || fullMessage.headers.get('From');
              } else {
                fromHeader = fullMessage.headers.from || fullMessage.headers.From || 
                             fullMessage.headers['from'] || fullMessage.headers['From'];
              }
              
              if (fromHeader) {
                console.log('Found From header:', fromHeader);
                const fromStr = String(fromHeader);
                const fromEmailMatch = fromStr.match(/<([^>]+)>/) || fromStr.match(/([a-zA-Z0-9._%+-]+@[a-zA-Z0-9.-]+\.[a-zA-Z]{2,})/);
                if (fromEmailMatch && !messageIdPattern.test(fromEmailMatch[1])) {
                  emailId = fromEmailMatch[1];
                  console.log('✓ Successfully extracted email from From header:', emailId);
                }
              }
            }
          } catch (retryError) {
            console.error('Error retrying sender extraction:', retryError);
          }
          
          // Final check - if still looks like Message-ID, show error
          if (messageIdPattern.test(emailId)) {
            const errorMsg = `Failed to extract sender email. Got Message-ID instead: ${emailId}. Please check the message headers manually.`;
            console.error(errorMsg);
            browser.notifications.create({
              type: 'basic',
              iconUrl: 'icon.png',
              title: 'Open in CRM - Error',
              message: 'Could not extract sender email. Check console for details.'
            });
            return;
          }
        }
    
        if (!emailId) {
      const errorMsg = 'Could not extract email ID from message.';
      console.error(errorMsg);
      browser.notifications.create({
        type: 'basic',
        iconUrl: 'icon.png',
        title: 'Open in CRM - Error',
        message: errorMsg
      });
      return;
    }
    
        console.log('Extracted email ID:', emailId);
        console.log('Sending to service...');
        
        // Prepare debug message object to send to service for inspection
        // ALWAYS create this, even if emailId extraction failed
        const debugMessage = {
          id: message.id,
          author: message.author,
          from: message.from,
          subject: message.subject,
          date: message.date,
          // Try to get full message data for debugging
          fullMessage: null,
          envelope: null,
          headers: null
        };
        
        // Try to get full message data for debugging
        try {
          const fullMsg = await browser.messages.getFull(message.id);
          console.log('Got full message for debugging:', fullMsg);
          debugMessage.fullMessage = fullMsg;
          debugMessage.envelope = fullMsg.envelope || null;
          
          // Convert headers to plain object if it's a Map
          if (fullMsg.headers) {
            if (typeof fullMsg.headers.get === 'function') {
              // It's a Map-like object
              debugMessage.headers = {};
              // Try to get common headers
              const headerKeys = ['From', 'from', 'Message-ID', 'message-id', 'Subject', 'subject', 'Date', 'date'];
              for (const key of headerKeys) {
                try {
                  const value = fullMsg.headers.get(key);
                  if (value !== undefined && value !== null) {
                    debugMessage.headers[key] = value;
                  }
                } catch (e) {
                  // Skip if can't get this header
                }
              }
            } else {
              // It's a plain object
              debugMessage.headers = fullMsg.headers;
            }
          }
        } catch (fullMsgError) {
          console.warn('Could not get full message for debugging:', fullMsgError);
        }
        
        console.log('Debug message object prepared:', JSON.stringify(debugMessage, null, 2));
        console.log('Debug message envelope:', debugMessage.envelope);
        console.log('Debug message headers:', debugMessage.headers);
        console.log('Debug message type check:', typeof debugMessage, 'is null?', debugMessage === null, 'is undefined?', debugMessage === undefined);
        console.log('Debug message has properties?', Object.keys(debugMessage).length > 0);
        
        // Send to service with debug information - ALWAYS send debug message
        console.log('=== About to call sendEmailToService ===');
        console.log('  - emailId:', emailId);
        console.log('  - debugMessage:', debugMessage);
        console.log('  - debugMessage type:', typeof debugMessage);
        console.log('  - debugMessage === null:', debugMessage === null);
        console.log('  - debugMessage === undefined:', debugMessage === undefined);
        
enqueueEmail(emailId, debugMessage);
        
     
        
      } catch (error) {
        console.error('Error opening in CRM:', error);
        console.error('Error stack:', error.stack);
        
        const errorMessage = error.message || 'Failed to open in CRM';
        browser.notifications.create({
          type: 'basic',
          iconUrl: 'icon.png',
          title: 'Open in CRM - Error',
          message: errorMessage
        });
      } finally {
        // Always reset processing flag
        isProcessing = false;
      }
  });
  console.log('✓ messageDisplayAction.onClicked listener registered successfully');
} else {
  console.error('✗ ERROR: browser.messageDisplayAction.onClicked is not available!');
  console.error('browser.messageDisplayAction:', browser.messageDisplayAction);
}
} catch (error) {
  console.error('✗ ERROR: Failed to register messageDisplayAction listener:', error);
  console.error('Error details:', error.message, error.stack);
}

// Auto-detect service port by trying common ports
async function autoDetectServicePort() {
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

// Auto-configure extension from service
async function autoConfigureFromService() {
  console.log('Attempting to auto-configure from service...');
  
  // If we don't have a port, try to auto-detect
  if (!servicePort || servicePort === DEFAULT_SERVICE_PORT) {
        const detectedPort = await autoDetectServicePort();
        if (detectedPort) {
      servicePort = detectedPort;
      console.log(`Auto-detected service port: ${servicePort}`);
    } else {
      console.log('Could not auto-detect port, using default:', DEFAULT_SERVICE_PORT);
      servicePort = DEFAULT_SERVICE_PORT;
    }
  }
  
  // Try to check service health
  try {
        const isHealthy = await checkServiceHealth();
        if (isHealthy) {
      console.log('Successfully auto-configured from service:');
      console.log('  Port:', servicePort);
      
      // Save settings for persistence
      await saveSettings();
      return true;
    } else {
      console.warn('Service health check failed');
      return false;
    }
  } catch (error) {
    console.warn('Auto-configuration failed:', error.message);
        return false;
  }
}

// Initialize on startup
loadSettings().then(async () => {
  console.log('ChatGPT Client Launcher extension loaded');
  console.log('Initial settings - Service URL:', serviceUrl, 'Port:', servicePort);
  
  // Auto-configure if port is missing or using default
  if (!servicePort || servicePort === DEFAULT_SERVICE_PORT) {
        console.log('Port not set, attempting auto-configuration...');
        await autoConfigureFromService();
  } else {
        // Settings exist, but still try to verify service is available
        console.log('Settings exist, verifying service is available...');
    try {
      const isHealthy = await checkServiceHealth();
      if (isHealthy) {
        console.log('Service is available and healthy');
      } else {
        console.warn('Service health check failed (non-critical)');
      }
    } catch (error) {
      console.warn('Could not verify service (non-critical):', error.message);
    }
  }
  
  // Log final settings
  console.log('Final settings - Service URL:', serviceUrl, 'Port:', servicePort);
  
  // Verify message display action is registered
  console.log('Message display action listener registered');
  
  // Debug: Check available APIs
  console.log('Available APIs:', {
    messageDisplay: !!browser.messageDisplay,
    mailTabs: !!browser.mailTabs,
    messages: !!browser.messages,
    tabs: !!browser.tabs
  });
}).catch((error) => {
  console.error('Error initializing extension:', error);
});

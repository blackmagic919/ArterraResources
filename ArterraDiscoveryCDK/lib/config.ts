export const deploymentAccount = '918734736030';
export const pipelineRegion = 'us-east-1';
export const productionRegions = ['us-east-1'] as const;

export const sourceRepository = 'blackmagic919/ArterraResources';
export const sourceBranch = 'main';
export const pipelineName = 'ArterraDiscovery';

export const domainName = 'playarterra.com';
export const serviceDomainName = `api.${domainName}`;
export const hostedZoneExportName = `${pipelineName}-HostedZoneId`;

// Public OAuth application IDs. Empty IDs leave the corresponding login disabled.
export const googleClientId = '715074923516-cr639cuk9uhrsjai1ge40lttsur7gkbs.apps.googleusercontent.com';
export const unityClientId = 'c9525e7f-446d-4015-8e88-befe48d42c62';
// AWS Secrets Manager secret containing a client_secret JSON field. Never put the value here.
export const googleClientSecretName = 'arterra/google-desktop-oauth';

export const versionCompatibilityAppConfigPath = '/applications/Arterra/environments/Global/configurations/version-compatibility';
// AWS AppConfig Agent Lambda extension (x86-64), published by AWS per region.
export const appConfigAgentLayerArns: Readonly<Record<string, string>> = {
  'us-east-1': 'arn:aws:lambda:us-east-1:027255383542:layer:AWS-AppConfig-Extension:356',
};

export const port = 9050;
export const instanceType = 't3.micro';

export const unit = (sessionTable: string, ticketTable: string, region: string) => `[Unit]
Description=Arterra NAT introduction service (LiteNetLib)
Wants=network-online.target
After=network-online.target

[Service]
Type=simple
User=arterra
Group=arterra
WorkingDirectory=/opt/arterra/discovery
ExecStart=/opt/arterra/discovery/Arterra.Discovery
Environment=ARTERRA_UDP_PORT=${port}
Environment=AWS_REGION=${region}
Environment=SESSION_TABLE=${sessionTable}
Environment=TICKET_TABLE=${ticketTable}
Environment=DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1
Restart=on-failure
RestartSec=5
KillSignal=SIGTERM
TimeoutStopSec=30
NoNewPrivileges=true
ProtectSystem=strict
ProtectHome=true
PrivateTmp=true

[Install]
WantedBy=multi-user.target
    `;

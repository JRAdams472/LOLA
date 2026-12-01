#!/usr/bin/env node

const host = (process.env.SONAR_HOST_URL ?? '').replace(/\/+$/, '');
const token = process.env.SONAR_TOKEN ?? '';
const projectKey = process.env.SONAR_PROJECT_KEY ?? 'LOLA';
const timeoutMs = Number.parseInt(process.env.SONAR_GATE_TIMEOUT_MS ?? '120000', 10);
const pollMs = Number.parseInt(process.env.SONAR_GATE_POLL_MS ?? '3000', 10);

if (!host || !token) {
  console.error('SONAR_HOST_URL and SONAR_TOKEN are required');
  process.exit(2);
}

const auth = Buffer.from(`${token}:`).toString('base64');
const url = `${host}/api/qualitygates/project_status?projectKey=${encodeURIComponent(projectKey)}`;
const started = Date.now();
let lastPending = 'no response yet';
let exitCode;

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

function describeConditions(projectStatus) {
  return (projectStatus.conditions ?? [])
    .map((condition) => {
      const actual = condition.actualValue ?? 'n/a';
      const threshold = condition.errorThreshold ?? 'n/a';
      return `${condition.metricKey}: ${condition.status} (actual ${actual}, threshold ${threshold})`;
    })
    .join('; ');
}

while (exitCode === undefined) {
  try {
    const response = await fetch(url, {
      headers: { authorization: `Basic ${auth}` },
      signal: AbortSignal.timeout(10_000),
    });

    if (response.status === 401 || response.status === 403) {
      await response.arrayBuffer().catch(() => {});
      console.error(`SonarQube quality-gate query was rejected with HTTP ${response.status}`);
      exitCode = 1;
      break;
    }

    if (response.status === 404) {
      await response.arrayBuffer().catch(() => {});
      lastPending = 'project status is not available yet';
    } else if (!response.ok) {
      await response.arrayBuffer().catch(() => {});
      lastPending = `quality-gate endpoint returned HTTP ${response.status}`;
    } else {
      const body = await response.json();
      const projectStatus = body.projectStatus ?? {};
      const status = projectStatus.status;

      if (status === 'OK') {
        console.log(`SonarQube quality gate for ${projectKey}: OK`);
        exitCode = 0;
        break;
      }

      if (status && status !== 'NONE') {
        console.error(`SonarQube quality gate for ${projectKey}: ${status}`);
        const details = describeConditions(projectStatus);
        if (details) console.error(details);
        exitCode = 1;
        break;
      }

      lastPending = 'quality-gate status is not computed yet';
    }
  } catch (error) {
    lastPending = error instanceof Error ? error.message : String(error);
  }

  const elapsed = Date.now() - started;
  if (elapsed >= timeoutMs) {
    console.error(`SonarQube quality gate for ${projectKey} did not reach OK within ${timeoutMs}ms`);
    console.error(`Last gate state: ${lastPending}`);
    exitCode = 1;
    break;
  }

  console.log(`Waiting for SonarQube quality gate (${lastPending})`);
  await sleep(pollMs);
}

process.exitCode = exitCode;

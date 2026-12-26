import { spawn } from 'node:child_process'
import { createInterface } from 'node:readline'

// Local protocol smoke test only: no model turn, credentials, or map writes.
const environment = { ...process.env }
for (const key of ['CODEX_THREAD_ID', 'CODEX_SESSION_ID', 'CODEX_TOOL_CALL_ID', 'CODEX_APP_TOOLS_PIPE_PATH']) delete environment[key]
const args = ['app-server', '--disable', 'shell_tool', '--disable', 'unified_exec',
  '--disable', 'apps', '--disable', 'plugins', '--disable', 'computer_use', '--disable', 'browser_use',
  '--disable', 'hooks', '--disable', 'multi_agent', '--disable', 'request_permissions_tool', '-c', 'mcp_servers={}']
const child = spawn('codex', args, { env: environment, stdio: ['pipe', 'pipe', 'pipe'], windowsHide: true })
const send = value => child.stdin.write(JSON.stringify(value) + '\n')
let state = 0, done = false
const timeout = setTimeout(() => finish(new Error('App-server handshake timed out')), 20000)
function finish(error) {
  if (done) return
  done = true; clearTimeout(timeout); child.kill()
  if (error) { console.error(error.message); process.exitCode = 1 }
  else console.log('PASS: local Codex app-server initialization and environment-free dynamic-tool thread')
}
child.on('error', finish)
child.on('exit', () => { if (!done) finish(new Error('App-server exited during initialization')) })
const lines = createInterface({ input: child.stdout })
lines.on('line', line => {
  let message
  try { message = JSON.parse(line) } catch { return finish(new Error('App-server returned invalid JSON')) }
  if (message.id === 1 && state === 0) {
    if (message.error) return finish(new Error('App-server rejected initialization: ' + message.error.message))
    state = 1
    send({ method: 'initialized', params: {} })
    send({ id: 2, method: 'thread/start', params: {
      cwd: process.cwd(), ephemeral: true, approvalPolicy: 'never', sandbox: 'read-only', environments: [],
      dynamicTools: [{ type: 'function', name: 'forgelink_scene_status', description: 'Read the current editor scene status.',
        inputSchema: { type: 'object', properties: {}, additionalProperties: false } }],
    } })
  } else if (message.id === 2 && state === 1) {
    if (message.error) return finish(new Error('App-server rejected restricted thread: ' + message.error.message))
    if (!message.result?.thread?.id) return finish(new Error('App-server did not create a thread'))
    finish()
  }
})
send({ id: 1, method: 'initialize', params: { clientInfo: { name: 'forgelink_test', version: '0.0.1' }, capabilities: { experimentalApi: true } } })

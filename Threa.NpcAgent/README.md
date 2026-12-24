# NPC table agent

Plays one table's agent-run NPCs. It connects to Threa's MCP endpoint with the table's agent key, waits until an NPC has something to decide, and has a language model decide it. The GM approves or rejects what the NPCs do, as with any agent (`design/NPC_AGENT_MCP.md`).

## Setting it up

`npcagent.json` names the models to choose from. A model's `Provider` is one of:

- `OpenAICompatible`: a local server (llama.cpp, Ollama, vLLM and others) or Azure Foundry. It needs an `Endpoint` ending in `/v1`, and the model must support tool calls. For Azure the endpoint is `https://<resource>.cognitiveservices.azure.com/openai/v1` and `ModelId` is the deployment's name.
- `Anthropic`: a Claude model, through Anthropic's own API.

Keys and private addresses don't belong in that file. Set them once as user secrets, from this folder:

```
dotnet user-secrets set "Models:local:Endpoint" "https://<your server>/v1"
dotnet user-secrets set "Models:azure:Endpoint" "https://<your resource>.cognitiveservices.azure.com/openai/v1"
dotnet user-secrets set "Models:azure:ApiKey" "<key>"
dotnet user-secrets set "Models:anthropic:ApiKey" "<key>"
dotnet user-secrets set "Table:Url" "https://<your Threa>/mcp"
```

Environment variables work too: `THREA_AGENT_` and the setting's name, with `__` for `:` (`THREA_AGENT_Models__azure__ApiKey`).

Also in `npcagent.json`:

- `Fallback` names the model to ask when this one can't answer. The local model falls back to `azure`; set `Models:local:Fallback` to `""` for none.
- `UsdPerMillionTokens` is what a model costs. Check the prices against your own contract: the agent only multiplies. A model without prices counts as free.
- `SpendLimitUsd` is the most one run may cost, by those prices. Free models go on when it is reached, and a decision under way is finished.
- `LogFolder` is where each run's log goes: what happened, what each decision did, and what it cost. By default that is `threa-npc-agent` in your local application data (`%LOCALAPPDATA%` on Windows).

## Playing

1. On the GM table page, create a key under **NPC Agent Access** and copy it.
2. `dotnet user-secrets set "Table:Key" "<key>"`
3. `dotnet run -- --model local`

While it runs, tell it what you want the NPCs to do, in the **NPC Agent** box on the table page or in its own window; only the agent sees it. The same box shows whether the agent is connected, its model, what it is doing and what it has cost, and marks each instruction as read and as done. In its window, `model anthropic` switches to another model from the next decision, `spent` says what the run has cost, `limit 10` changes the spending limit, and `quit` stops. NPCs marked as run by the GM are left alone.

### Plans

For NPCs that will do much the same for some rounds, the model proposes a plan ("hold the door, shoot whoever is closest, yield when badly hurt"). You approve it once, under **NPC Agent Proposals**; the text shows everything it can do. After that the NPCs follow it without asking you or the model about each action, and the agent decides again when the plan ends or doesn't cover something. **NPC Plans in Play** on the same page shows each plan and what was last done by it, with a button to stop it. You can also ask for one by typing it to the agent ("make a plan for the guards: ...").

## When something fails

- **The model doesn't answer:** the agent asks its fallback instead, and goes back to the first model once that answers again.
- **No model answers, or the spending limit is reached:** the agent says so and the NPCs play safe: they defend passively, buy back no time, and answer called rolls without a boost. Everything else waits for a model or for you.
- **The models refuse the same thing three times:** the agent lets it go and plays on.
- **Threa can't be reached:** it tries again until it can, then reads the table afresh.
- **The key was replaced or revoked, or the table ended:** it stops.

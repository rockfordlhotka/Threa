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

## Playing

1. On the GM table page, create a key under **NPC Agent Access** and copy it.
2. `dotnet user-secrets set "Table:Key" "<key>"`
3. `dotnet run -- --model local`

While it runs, type what you want the NPCs to do; only the agent sees it. `model anthropic` switches to another model from the next decision, and `quit` stops. NPCs marked as run by the GM are left alone.

## When something fails

- **The model doesn't answer:** the agent says so and tries again after 15 seconds, then less often. Meanwhile the NPCs do nothing new. If the model refuses the same thing three times, the agent lets it go and plays on.
- **Threa can't be reached:** it tries again until it can, then reads the table afresh.
- **The key was replaced or revoked, or the table ended:** it stops.

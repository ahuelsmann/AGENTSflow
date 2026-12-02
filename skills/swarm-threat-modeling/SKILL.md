---
name: swarm-threat-modeling
description: Model security risks of scoped changes to authentication, external inputs, network exposure, dependency reachability, or external device commands.
---

# Swarm threat modeling

Use the assigned issue, design, or exact head/base comparison as the boundary. Follow the workspace secrets protocol. Trace affected inputs and commands from source to destination. Identify assets, trust boundaries, authentication and authorization checks, and possible consequences across APIs, clients, local runtime services, and external gateways only where the change touches them.

For each material scenario, give preconditions, the reachable path, impact, existing controls, and evidence. Distinguish a scanner match from demonstrated application reachability. Label assumptions and unknowns. Describe potential operational or physical consequences separately when external device or infrastructure commands are involved.

Return prioritized findings, proposed mitigations, and a verification method or negative test to the assigned Quality owner. Route cross-team decisions through the COO or designated coordinator. Live probing, equipment commands, code changes, publication, and acceptance of residual risk each require authorization within the assignment.

Method reference: [OWASP Threat Modeling](https://community.owasp.org/Threat_Modeling).

# Framework designs

These documents explain proposed changes and their trade-offs. **Examples are not usage
instructions.** For the current API, read the [guides](../docs/README.md).

## Fullstack Preview

Start with the [roadmap](../ROADMAP.md). The
[tracking issue](https://github.com/matengo/NetWasm.UI/issues/191) and
[milestone](https://github.com/matengo/NetWasm.UI/milestone/1) track delivery, not the status
of a particular API in a released package.

| Design | Question |
|---|---|
| [0001: Fullstack architecture](0001-fullstack-architecture.md) | What should a newly generated app do, and how do we measure it? |
| [0002: Concurrent SSR](0002-concurrent-ssr.md) | What belongs to one render, and what happens under load? |
| [0003: Application builder](0003-application-builder.md) | Who owns services, routing and mounted roots in the browser? |
| [0004: Server Functions](0004-server-functions.md) | How do a local call and an HTTP call enforce the same contract? |
| [0005: Queries and hydration](0005-queries-and-hydration.md) | When do two readers share work, and when must the client fetch again? |
| [0006: Realtime events](0006-realtime.md) | How do server events reach components without leaking across users or tenants? |
| [0007: Push invalidation](0007-push-invalidation.md) | How does one user's change refresh another user's view without sending data, and without changing a form under the user? |

## Maintaining a design

Use the next four-digit number and a short name. Give a concrete example, state what is out
of scope and explain the alternatives, cost, compatibility, migration and acceptance tests.
Link the issue for discussion and the PRs that implement the decision. Keep the status in
the design:

- **Proposed:** open for review; names and behavior can change.
- **Accepted:** the approach is agreed, not necessarily implemented.
- **Implemented:** link the implementation and the user guide for the supported behavior.
- **Superseded:** link the replacement and keep the reasoning available.

Merging a proposal alone does not ship an API. Keep proposals out of `docs/README.md` and
`llms.txt`: they index the user guides. When the code lands, update those guides and the
changelog as described in [Contributing](../CONTRIBUTING.md#docs-for-ai-assistants).

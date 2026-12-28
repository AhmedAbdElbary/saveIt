# Configurable operational limits

## User prompts

> for all limits, i want them to be configurations based, with default values such as but not limited to MaximumCandidateEvaluations , MaximumExecutionTime MaximumDemandRows ,...
> also add comments showing the purpose and impact of each limit
> Intorduce an md file for developer explaining these limits as business logic and what is the physical impact of each of these settings

> yes

> yes

## Agent questions and user answers

- Agent question: One scope decision first: does **“all limits”** include the approved **10 km individual-length maximum, 64-character line-ID limit, and 128-code-point name limit**, or only operational limits such as rows, expanded pieces, evaluations, and execution time? I recommend configuring operational limits through trusted server configuration while retaining the length/text contract limits. User-requested budgets would still never exceed server-configured ceilings.
- User answer: yes
- Agent question: Does “yes” approve my recommendation: **configure operational limits only**, while keeping the 10 km length maximum and 64/128-character text limits fixed?
- User answer: yes

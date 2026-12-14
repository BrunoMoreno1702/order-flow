# ADR 0002: Nunca executar com cotação velha

**Status:** aceita

## Contexto

O provedor de cotação falha (timeout, 429, 5xx). Seria tentador usar a última cotação conhecida como fallback e executar a ordem mesmo assim. Só que um preço velho executa a ordem pelo valor errado, e esse erro é pior que um atraso ou uma rejeição explícita.

## Decisão

- Uma cotação vale por 60 s, contados do instante em que o provedor a gerou (ou em que foi buscada, nos provedores reais). Fora disso, é falha transitória (`StaleQuoteException`), nunca execução.
- Sem fallback para uma cotação antiga. A falha segue a política de retry: Polly no processo, fila de retry, e `REJECTED` com `QUOTE_UNAVAILABLE` na 4ª tentativa.
- O cache dos provedores reais (15 s para ações, 30 s para câmbio) fica sempre dentro dos 60 s, e o `quoteAt` gravado é o da busca mais antiga entre preço e câmbio.

## Consequências

- Com o provedor fora, as ordens demoram até cerca de 40 s e são rejeitadas. Nunca saem com preço errado.
- O cliente vê o motivo (`QUOTE_UNAVAILABLE`) e pode reenviar com outra `Idempotency-Key`.
- Fora do pregão, o Finnhub devolve o último negócio do dia. Tratar o horário de mercado ficou fora do escopo.

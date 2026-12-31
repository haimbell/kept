# Deploy on Kubernetes (Helm)

The chart is in [`deploy/helm/kept`](../../deploy/helm/kept). Migrations run in the pod's init container before the app starts.

## Try it

```sh
helm install kept deploy/helm/kept --set postgres.password=<password>
kubectl port-forward svc/kept 8080:80
```

Open http://localhost:8080 and finish first-run setup. The bundled Postgres is for trying Kept out.

## Production

Bring your own PostgreSQL (with the [pgvector](https://github.com/pgvector/pgvector) extension available), ingress and TLS:

```yaml
# values.prod.yaml
postgres:
  enabled: false
externalDatabase:
  existingSecret: kept-db          # a Secret holding the full connection string
  key: connection-string
ingress:
  enabled: true
  className: nginx
  host: kept.example.com
  tls:
    - secretName: kept-tls
      hosts: [kept.example.com]
```

```sh
kubectl create secret generic kept-db \
  --from-literal=connection-string='Host=db.example.com;Database=kept;Username=kept;Password=...'
helm install kept deploy/helm/kept -f values.prod.yaml
```

Instead of `existingSecret`, `externalDatabase.connectionString` takes the string directly. The chart sets `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` (the same as `KEPT_BEHIND_PROXY=true` in Compose), so redirect URIs use https behind the ingress.

## Image

`image.repository` defaults to `ghcr.io/haimbell/kept` and `image.tag` to the chart's `appVersion`. Images are published to GHCR: `:main` follows main, and release tags `v1.2.3` publish `:1.2.3` and `:latest`. Every commit on main also gets `:sha-<first 7 characters>`.

**In production, pin a fixed version.** `main` and `latest` move. If a container restarts, Kubernetes can pull a newer image into the same pod, and the migrations don't run again because init containers only run when a pod starts. The new code then meets an old database.

```yaml
# values.prod.yaml
image:
  tag: sha-1a2b3c4   # or a release, such as 1.2.3
```

To upgrade, change the tag and run `helm upgrade kept deploy/helm/kept -f values.prod.yaml`. The new pod runs the migrations before the app starts.

## Values

All values are documented in [values.yaml](../../deploy/helm/kept/values.yaml):

| Values | What they do |
|---|---|
| `postgres.*`, `externalDatabase.*` | Bundled Postgres or your own. |
| `ingress.*`, `service.*` | How Kept is reached. |
| `oidc.*` | Single sign-on; see [Single sign-on](../sso.md). |
| `google.*`, `slack.*`, `atlassian.*` | Optional connector overrides; see [Connectors](../connectors/README.md). Secrets can come from `existingSecret`. |
| `push.subject` | Web Push contact; see [Notifications](../notifications.md). |
| `logging.format`, `logging.level` | Logs (JSON by default here); see [Configuration](../configuration.md#logs). |
| `env` | Extra environment for the app, for any other setting in [Configuration](../configuration.md). |
| `replicaCount`, `resources`, `nodeSelector`, `tolerations`, `affinity` | The usual. The background runner is safe across replicas. |

## HTTPS

Web Push and the claude.ai connector need HTTPS, so enable the ingress with TLS.

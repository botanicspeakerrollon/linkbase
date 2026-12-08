# Deploying Linkbase

Examples to copy, for any Kubernetes or OpenShift cluster, with or without Argo CD. They all run the same image (see
`Dockerfile`), and differ only in how traffic reaches it. Every app setting is in
[operations](../docs/operations.md#configuration).

| Folder | What it is |
| --- | --- |
| `kustomize/base` | The Deployment, Service, ConfigMap and NetworkPolicy every deployment has |
| `kustomize/overlays/openshift` | Adds a Route, and uses the internal OpenShift registry's image |
| `kustomize/overlays/kubernetes` | Adds an Ingress, for AKS, EKS or any cluster with an ingress controller |
| `kustomize/overlays/dev` | Adds a throwaway Postgres and its Secret, for trying it in an empty cluster. Never for real data |
| `helm/linkbase` | The same as a Helm chart: Route or Ingress by values |
| `kustomize/overlays/openshift-demo` | The [demo on OpenShift](#the-demo-on-openshift): the OpenShift overlay with example data, and a monitoring system and a vulnerability scanner to refresh from. Never for real data |
| `kustomize/apm-demo` | The demo's stand-in monitoring system and vulnerability scanner, small Python servers |
| `kustomize/throwaway-postgres` | The Postgres the `dev` and `openshift-demo` overlays use |
| `argocd` | An Argo CD `Application` for the OpenShift overlay, and one for the Helm chart |
| `azure` | The demo on Azure Container Apps with a Key Vault, from one script. See [its README](azure/README.md) |

## Before deploying

1. **An image** in a registry the cluster can pull from: built by `.gitlab-ci.yml` into the GitLab registry, or by hand
   with `docker build`. Set it in the overlay's `images` entry or the chart's `image` values.
2. **A Postgres database**, usually the platform's own, and a user who can create tables in it.
3. **A Secret named `linkbase-secrets`** in the namespace, with at least `ConnectionStrings__Linkbase`. See
   `kustomize/base/secret.example.yaml`. Create it by hand or with your secret store (Vault, Sealed Secrets, External
   Secrets); it's never in this repo. The Helm chart can make one from values instead, but then the secret is in your
   values.

## Deploying

```powershell
kubectl apply -k deploy/kustomize/overlays/openshift      # or oc apply -k, or overlays/kubernetes
helm install linkbase deploy/helm/linkbase --set existingSecret=linkbase-secrets --set route.enabled=true
kubectl apply -f deploy/argocd/linkbase-kustomize.yaml    # Argo CD, after changing its repoURL
```

## The demo on OpenShift

The demo that `docker-compose.demo.yml` runs, on a cluster, with the ArchiMate model's `is_running` and `worst_open_finding`
fields refreshed over HTTP from `models/archimate/apm/server.py` and `models/archimate/scanner/server.py` (see
[refresh sources](../docs/refresh-sources.md)). Each server runs
from a stock Python image with its script and answers in a ConfigMap, so only Linkbase needs building. From the repo root:

```powershell
oc new-project linkbase-demo
```

```powershell
oc new-build --name linkbase --binary --strategy docker
```

```powershell
oc start-build linkbase --from-repo=. --follow
```

```powershell
oc apply -k deploy/kustomize/overlays/openshift-demo
```

```powershell
oc get route linkbase
```

`--from-repo` sends what's committed and nothing else; `--from-dir` would upload local data and settings too. To use an
image built elsewhere, change the overlay's `images` entry instead.

- **A project of its own.** It has a Deployment and a Secret with the same names as a real Linkbase, so don't apply it
  where one runs. For another project name, change `namespace` and the image's `newName` in the overlay.
- **No password.** Anyone who can reach the Route can sign in as any of the demo's made-up people and change its data.
  Delete the project when the demo is over, or limit who reaches the Route.
- **Throwaway data.** Postgres keeps it in the pod. If that pod is replaced, run `oc rollout restart deployment/linkbase`
  to load the examples again.
- **Images.** Python and Postgres come from Docker Hub. Behind a mirror, change the `images` entries here and in
  `kustomize/apm-demo`.
- **Showing it.** The Refresh page of the ArchiMate model counts the 60 monitored components, field by field. Their record pages say
  which host each value came from. `APM_SPEED` in `kustomize/apm-demo/apm.yaml` plays the script faster.

To remove it all: `oc delete project linkbase-demo`.

## How it behaves

- **Migrations** run in each pod's `migrate` init container, from the same image with the same settings, before the app
  starts. EF Core holds a database lock while it migrates, so pods starting together take turns. No Helm hook or Argo CD
  hook is needed, and a failed migration stops the pod before it takes traffic.
- **Probes**: startup and readiness use `/health/ready` (every model's database reachable and migrated), liveness uses
  `/health/live` (the process is up).
- **Security**: non-root, no privilege escalation, every capability dropped, a read-only root filesystem with an
  `emptyDir` at `/tmp`, and no fixed user id, so OpenShift's restricted policy accepts it as it is.
- **Replicas**: one by default. Blazor Server keeps each browser on one pod, so more needs sticky sessions: an OpenShift
  Route has them by default, and the Kubernetes Ingress asks ingress-nginx for them.
- **TLS** ends at the Route or Ingress. The app trusts its `X-Forwarded-Proto` and doesn't redirect to HTTPS itself.
  It must be at the root of its host, not under a path.
- **Logs** are JSON on stdout. Set `OTEL_EXPORTER_OTLP_ENDPOINT` in the ConfigMap to send traces, metrics and logs to an
  OpenTelemetry collector as well.

## GitOps

On the default branch, `.gitlab-ci.yml`'s `deploy-tag` job can point an overlay at the image it just built and push that
commit, for Argo CD to roll out. It runs once `GITOPS_TOKEN` is set, and `GITOPS_OVERLAY` picks the overlay.

## Checked

Each overlay renders with `kubectl kustomize`, the chart passes `helm lint` and renders with a Route or an Ingress, and every
rendered object validates against the Kubernetes 1.30 schemas with kubeconform (OpenShift's Route has no schema there, and
is skipped). The `openshift-demo` containers have also been run in Docker as an arbitrary user id with every capability
dropped and the same memory limits. None of it has been applied to a real cluster yet, so the `oc` commands above are
untried.

{{/* Chart name, release-scoped full name and labels. */}}
{{- define "devecho.name" -}}
{{- default .Chart.Name .Values.nameOverride | trunc 63 | trimSuffix "-" }}
{{- end }}

{{- define "devecho.fullname" -}}
{{- if .Values.fullnameOverride }}
{{- .Values.fullnameOverride | trunc 63 | trimSuffix "-" }}
{{- else }}
{{- $name := default .Chart.Name .Values.nameOverride }}
{{- if contains $name .Release.Name }}
{{- .Release.Name | trunc 63 | trimSuffix "-" }}
{{- else }}
{{- printf "%s-%s" .Release.Name $name | trunc 63 | trimSuffix "-" }}
{{- end }}
{{- end }}
{{- end }}

{{- define "devecho.selectorLabels" -}}
app.kubernetes.io/name: {{ include "devecho.name" . }}
app.kubernetes.io/instance: {{ .Release.Name }}
{{- end }}

{{- define "devecho.labels" -}}
helm.sh/chart: {{ printf "%s-%s" .Chart.Name .Chart.Version | replace "+" "_" | trunc 63 | trimSuffix "-" }}
{{ include "devecho.selectorLabels" . }}
app.kubernetes.io/version: {{ .Chart.AppVersion | quote }}
app.kubernetes.io/managed-by: {{ .Release.Service }}
{{- end }}

{{- define "devecho.serviceAccountName" -}}
{{- if .Values.serviceAccount.create }}
{{- default (include "devecho.fullname" .) .Values.serviceAccount.name }}
{{- else }}
{{- default "default" .Values.serviceAccount.name }}
{{- end }}
{{- end }}

{{- define "devecho.image" -}}
{{- if .Values.image.digest }}
{{- printf "%s@%s" .Values.image.repository .Values.image.digest }}
{{- else }}
{{- printf "%s:%s" .Values.image.repository (default .Chart.AppVersion .Values.image.tag | toString) }}
{{- end }}
{{- end }}

{{/* The admin path as the server normalises it: leading slash, no trailing slash. */}}
{{- define "devecho.adminPath" -}}
{{- $p := trimSuffix "/" (default "/admin" .Values.config.adminPath) }}
{{- if not (hasPrefix "/" $p) }}{{ $p = printf "/%s" $p }}{{ end }}
{{- $p }}
{{- end }}

{{- define "devecho.isSingleton" -}}
{{- if eq .Values.workload.kind "Singleton" }}true{{ end }}
{{- end }}

{{- define "devecho.accessModes" -}}
{{- if .Values.persistence.accessModes }}
{{- toYaml .Values.persistence.accessModes }}
{{- else if include "devecho.isSingleton" . -}}
- ReadWriteOncePod
{{- else -}}
- ReadWriteOnce
{{- end }}
{{- end }}

{{- define "devecho.seedConfigMap" -}}
{{- if .Values.seed.existingConfigMap }}{{ .Values.seed.existingConfigMap }}{{ else if .Values.seed.flows }}{{ include "devecho.fullname" . }}-seed{{ end }}
{{- end }}

{{/* "true" when DevEcho should read X-Forwarded-* headers: forwardedHeaders.enabled, where "auto" means
     "behind the chart's ingress or HTTPRoute". */}}
{{- define "devecho.forwardedHeaders" -}}
{{- $setting := .Values.forwardedHeaders.enabled | toString -}}
{{- if eq $setting "auto" -}}
{{- or .Values.ingress.enabled .Values.httpRoute.enabled | toString -}}
{{- else if has $setting (list "true" "false") -}}
{{- $setting -}}
{{- else -}}
{{- fail "forwardedHeaders.enabled must be auto, true or false" -}}
{{- end -}}
{{- end }}

{{/* Admin host names: config.adminHosts plus every ingress host and exact HTTPRoute host name. */}}
{{- define "devecho.adminHosts" -}}
{{- $hosts := list }}
{{- range .Values.config.adminHosts }}{{ $hosts = append $hosts . }}{{ end }}
{{- if .Values.ingress.enabled }}
{{- range .Values.ingress.hosts }}{{ if .host }}{{ $hosts = append $hosts .host }}{{ end }}{{ end }}
{{- end }}
{{- if .Values.httpRoute.enabled }}
{{- range .Values.httpRoute.hostnames }}{{ if and . (not (hasPrefix "*" .)) }}{{ $hosts = append $hosts . }}{{ end }}{{ end }}
{{- end }}
{{- toJson (uniq $hosts) }}
{{- end }}

{{/* The pod template shared by the StatefulSet and the Singleton. */}}
{{- define "devecho.podTemplate" -}}
{{- $admin := include "devecho.adminPath" . -}}
{{- $seedCm := include "devecho.seedConfigMap" . -}}
{{- $lb := .Values.loadBalancer -}}
metadata:
  labels:
    {{- include "devecho.labels" . | nindent 4 }}
    {{- with .Values.podLabels }}
    {{- toYaml . | nindent 4 }}
    {{- end }}
  {{- $annotations := deepCopy .Values.podAnnotations }}
  {{- with .Values.openTelemetry.autoInstrumentation }}
  {{- if .enabled }}
  {{- /* The OpenTelemetry Operator's webhook injects .NET auto-instrumentation into our container only. */}}
  {{- $_ := set $annotations "instrumentation.opentelemetry.io/inject-dotnet" (.instrumentation | default "true" | toString) }}
  {{- $_ := set $annotations "instrumentation.opentelemetry.io/container-names" "devecho" }}
  {{- end }}
  {{- end }}
  {{- if .Values.seed.flows }}
  {{- $_ := set $annotations "checksum/seed" (toJson .Values.seed.flows | sha256sum) }}
  {{- end }}
  {{- with $annotations }}
  annotations:
    {{- toYaml . | nindent 4 }}
  {{- end }}
spec:
  serviceAccountName: {{ include "devecho.serviceAccountName" . }}
  automountServiceAccountToken: {{ .Values.serviceAccount.automountServiceAccountToken }}
  {{- with .Values.imagePullSecrets }}
  imagePullSecrets:
    {{- toYaml . | nindent 4 }}
  {{- end }}
  {{- with .Values.priorityClassName }}
  priorityClassName: {{ . }}
  {{- end }}
  terminationGracePeriodSeconds: {{ .Values.terminationGracePeriodSeconds }}
  securityContext:
    {{- toYaml .Values.podSecurityContext | nindent 4 }}
  containers:
    - name: devecho
      image: {{ include "devecho.image" . | quote }}
      imagePullPolicy: {{ .Values.image.pullPolicy }}
      securityContext:
        {{- toYaml .Values.securityContext | nindent 8 }}
      ports:
        - name: http
          containerPort: 8080
          protocol: TCP
        {{- if .Values.config.smtp.enabled }}
        - name: smtp
          containerPort: 2525
          protocol: TCP
        {{- end }}
        {{- if .Values.config.httpProxy.enabled }}
        - name: proxy
          containerPort: 8888
          protocol: TCP
        {{- end }}
      env:
        - name: DevEcho__AdminPath
          value: {{ $admin | quote }}
        - name: DevEcho__RedirectRootToAdmin
          value: {{ .Values.config.redirectRootToAdmin | toString | quote }}
        {{- if eq (include "devecho.forwardedHeaders" .) "true" }}
        - name: DevEcho__ForwardedHeaders__Enabled
          value: "true"
        {{- range $i, $n := .Values.forwardedHeaders.knownNetworks }}
        - name: DevEcho__ForwardedHeaders__KnownNetworks__{{ $i }}
          value: {{ $n | quote }}
        {{- end }}
        {{- range $i, $p := .Values.forwardedHeaders.knownProxies }}
        - name: DevEcho__ForwardedHeaders__KnownProxies__{{ $i }}
          value: {{ $p | quote }}
        {{- end }}
        {{- end }}
        - name: DevEcho__HistoryRetention
          value: {{ .Values.config.historyRetention | quote }}
        - name: DevEcho__HistoryCleanupInterval
          value: {{ .Values.config.historyCleanupInterval | quote }}
        {{- range $i, $h := (include "devecho.adminHosts" . | fromJsonArray) }}
        - name: DevEcho__AdminHosts__{{ $i }}
          value: {{ $h | quote }}
        {{- end }}
        {{- if $seedCm }}
        - name: DevEcho__SeedFile
          value: /seed/{{ .Values.seed.key }}
        {{- else if .Values.config.seedFile }}
        - name: DevEcho__SeedFile
          value: {{ .Values.config.seedFile | quote }}
        {{- end }}
        - name: DevEcho__SeedMode
          value: {{ .Values.config.seedMode | quote }}
        - name: DevEcho__Smtp__Enabled
          value: {{ .Values.config.smtp.enabled | toString | quote }}
        {{- $smtpHost := .Values.config.smtp.publicHost | default (and $lb.enabled $lb.publicHost) }}
        {{- if $smtpHost }}
        - name: DevEcho__Smtp__PublicHost
          value: {{ $smtpHost | quote }}
        {{- end }}
        {{- $smtpPort := .Values.config.smtp.publicPort | default (and $lb.enabled (ne (int $lb.ports.smtp) 2525) (ne (int $lb.ports.smtp) 0) $lb.ports.smtp) }}
        {{- if $smtpPort }}
        - name: DevEcho__Smtp__PublicPort
          value: {{ $smtpPort | toString | quote }}
        {{- end }}
        - name: DevEcho__HttpProxy__Enabled
          value: {{ .Values.config.httpProxy.enabled | toString | quote }}
        {{- $proxyHost := .Values.config.httpProxy.publicHost | default (and $lb.enabled $lb.publicHost) }}
        {{- if $proxyHost }}
        - name: DevEcho__HttpProxy__PublicHost
          value: {{ $proxyHost | quote }}
        {{- end }}
        {{- $proxyPort := .Values.config.httpProxy.publicPort | default (and $lb.enabled (ne (int $lb.ports.proxy) 8888) (ne (int $lb.ports.proxy) 0) $lb.ports.proxy) }}
        {{- if $proxyPort }}
        - name: DevEcho__HttpProxy__PublicPort
          value: {{ $proxyPort | toString | quote }}
        {{- end }}
        {{- range $i, $c := .Values.config.httpProxy.allowedClients }}
        - name: DevEcho__HttpProxy__AllowedClients__{{ $i }}
          value: {{ $c | quote }}
        {{- end }}
        {{- if .Values.openTelemetry.autoInstrumentation.enabled }}
        - name: OTEL_SERVICE_NAME
          value: {{ .Values.openTelemetry.serviceName | default (include "devecho.fullname" .) | quote }}
        {{- end }}
        {{- with .Values.extraEnv }}
        {{- toYaml . | nindent 8 }}
        {{- end }}
      {{- with .Values.extraEnvFrom }}
      envFrom:
        {{- toYaml . | nindent 8 }}
      {{- end }}
      {{- with .Values.probes.startup }}
      {{- if .enabled }}
      startupProbe:
        httpGet:
          path: {{ printf "%s%s" $admin .path }}
          port: http
        periodSeconds: {{ .periodSeconds }}
        timeoutSeconds: {{ .timeoutSeconds }}
        failureThreshold: {{ .failureThreshold }}
      {{- end }}
      {{- end }}
      {{- with .Values.probes.readiness }}
      {{- if .enabled }}
      readinessProbe:
        httpGet:
          path: {{ printf "%s%s" $admin .path }}
          port: http
        periodSeconds: {{ .periodSeconds }}
        timeoutSeconds: {{ .timeoutSeconds }}
        failureThreshold: {{ .failureThreshold }}
      {{- end }}
      {{- end }}
      {{- with .Values.probes.liveness }}
      {{- if .enabled }}
      livenessProbe:
        httpGet:
          path: {{ printf "%s%s" $admin .path }}
          port: http
        periodSeconds: {{ .periodSeconds }}
        timeoutSeconds: {{ .timeoutSeconds }}
        failureThreshold: {{ .failureThreshold }}
      {{- end }}
      {{- end }}
      resources:
        {{- toYaml .Values.resources | nindent 8 }}
      volumeMounts:
        {{- /* A Singleton mounts its storage entry itself; an explicit mount here is kept as written. */}}
        - name: data
          mountPath: /data
        - name: tmp
          mountPath: /tmp
        {{- if $seedCm }}
        - name: seed
          mountPath: /seed
          readOnly: true
        {{- end }}
        {{- with .Values.extraVolumeMounts }}
        {{- toYaml . | nindent 8 }}
        {{- end }}
  {{- $tmp := dict "sizeLimit" .Values.tmp.sizeLimit }}
  {{- with .Values.tmp.medium }}{{ $_ := set $tmp "medium" . }}{{ end }}
  {{- $volumes := list (dict "name" "tmp" "emptyDir" $tmp) }}
  {{- if not .Values.persistence.enabled }}
  {{- $volumes = append $volumes (dict "name" "data" "emptyDir" (dict)) }}
  {{- end }}
  {{- if $seedCm }}
  {{- $volumes = append $volumes (dict "name" "seed" "configMap" (dict "name" $seedCm "items" (list (dict "key" .Values.seed.key "path" .Values.seed.key)))) }}
  {{- end }}
  {{- $volumes = concat $volumes .Values.extraVolumes }}
  {{- with $volumes }}
  volumes:
    {{- toYaml . | nindent 4 }}
  {{- end }}
  {{- with .Values.nodeSelector }}
  nodeSelector:
    {{- toYaml . | nindent 4 }}
  {{- end }}
  {{- with .Values.affinity }}
  affinity:
    {{- toYaml . | nindent 4 }}
  {{- end }}
  {{- with .Values.tolerations }}
  tolerations:
    {{- toYaml . | nindent 4 }}
  {{- end }}
{{- end }}

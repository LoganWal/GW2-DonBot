.services.watchtower.environment as $env
| ($env.WATCHTOWER_LABEL_ENABLE == "true")
  and ($env.WATCHTOWER_SCOPE == .name)
  and (.name != null and .name != "")
  and ([
    .services | to_entries[]
    | select(.value.labels["com.centurylinklabs.watchtower.enable"] == "true")
    | select(.value.labels["com.centurylinklabs.watchtower.scope"] == $env.WATCHTOWER_SCOPE)
    | .key
  ] | sort == ["donbot", "donbot-api", "donbot-web"])

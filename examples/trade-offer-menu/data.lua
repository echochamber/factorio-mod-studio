require("prototypes.menus.trade-offer-styles")

data:extend({
  {
    type = "custom-input",
    name = "trade-offer-toggle",
    key_sequence = "ALT + O",
    consuming = "none"
  },
  {
    type = "shortcut",
    name = "trade-offer-shortcut",
    action = "lua",
    associated_control_input = "trade-offer-toggle",
    icon = "__base__/graphics/icons/electronic-circuit.png",
    icon_size = 64,
    small_icon = "__base__/graphics/icons/electronic-circuit.png",
    small_icon_size = 64
  }
})

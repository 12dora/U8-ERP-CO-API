"""复合写入路由（POST /v1/co/transactions）。注册见 co_routes.POST_ROUTES。"""

from u8co_api.co_bridge import COMPOSE_API_PATH, COMPOSE_BRIDGE_PATH, COMPOSE_ROUTE
from u8co_api.co_compose import run_compose
from u8co_api.co_models_compose import COMPOSE_HELP, CoComposeIn, CoComposeOut
from u8co_api.co_table import TAG_CO, CoRoute

COMPOSE_ROUTES = (
    CoRoute(
        COMPOSE_API_PATH,
        COMPOSE_BRIDGE_PATH,
        CoComposeIn,
        CoComposeOut,
        "复合写入（单事务多步）",
        COMPOSE_HELP,
        "coTransactions",
        f"co:{COMPOSE_ROUTE}",
        TAG_CO,
        runner=run_compose,
        own_dry=True,
    ),
)

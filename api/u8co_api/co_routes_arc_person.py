"""人员设置 / 取消业务员、人员对应操作员路由（写）。注册见 co_routes.register_co_routes。"""

from u8co_api.co_models_arc_person_op import PERSON_OPERATOR_HELP, ArcPersonOperatorIn, ArcPersonOperatorOut
from u8co_api.co_models_arc_person_sales import PERSON_SALESPERSON_HELP, ArcPersonSalespersonIn, ArcPersonSalespersonOut
from u8co_api.co_routes_gl_arc import TAG_ARC
from u8co_api.co_table import CoRoute

ARC_PERSON_ROUTES = (
    CoRoute(
        "/v1/co/archives/person_salesperson",
        "/v1/archives/person_salesperson",
        ArcPersonSalespersonIn,
        ArcPersonSalespersonOut,
        "设置或取消人员的业务员身份",
        PERSON_SALESPERSON_HELP,
        "coArchivePersonSalesperson",
        "co:archives/person_salesperson",
        TAG_ARC,
        keep_null=True,
    ),
    CoRoute(
        "/v1/co/archives/person_operator",
        "/v1/archives/person_operator",
        ArcPersonOperatorIn,
        ArcPersonOperatorOut,
        "建立或解除人员与操作员的对应",
        PERSON_OPERATOR_HELP,
        "coArchivePersonOperator",
        "co:archives/person_operator",
        TAG_ARC,
        keep_null=True,
    ),
)

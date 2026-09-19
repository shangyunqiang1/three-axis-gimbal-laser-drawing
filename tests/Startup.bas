'Startup.bas是系统自动生成的，建议用户不要修改文件内容。
'控制器最大轴数
GLOBAL CONST Control_MaxAxis = 64
RAPIDSTOP(2) '先停止所有轴
'初始化还原轴类型
GLOBAL Fori
FOR Fori = 0 TO Control_MaxAxis - 1
    AXIS_ADDRESS(Fori) = 0
    AXIS_ENABLE(Fori) = 0
    ATYPE(Fori) = 0
    WAIT IDLE(Fori)
NEXT

'轴别名

'用户插入内容

Axis_Init() '轴配置

'用户插入内容

END

'/*************************************************************
'Description:	//本地轴及扩展轴初始化
'Input:	//
'Output:	//
'Return:	//
'*************************************************************/
GLOBAL SUB Axis_Init()
    AXIS_ADDRESS(0) = (-1<<16) + 0 '映射轴号
    AXIS_ADDRESS(1) = (-1<<16) + 1 '映射轴号
    AXIS_ADDRESS(2) = (-1<<16) + 2 '映射轴号
    BASE(0, 1, 2)
    ATYPE = 0, 0, 0
    UNITS = 1.000, 1.000, 1.000
    SPEED = 1000.000, 1000.000, 1000.000
    ACCEL = 10000.000, 10000.000, 10000.000
    DECEL = 0.000, 0.000, 0.000
    SRAMP = 0.000, 0.000, 0.000
    FS_LIMIT = 200000000.000, 200000000.000, 200000000.000
    RS_LIMIT = -200000000.000, -200000000.000, -200000000.000
    REV_IN = -1, -1, -1
    FWD_IN = -1, -1, -1
    DATUM_IN = -1, -1, -1
    ALM_IN = -1, -1, -1
    AXISEMG_IN = -1, -1, -1

    '方向
    BASE(0)
    INVERT_STEP = 256*100+0
    ENCODER_RATIO(1, 1)

    '方向
    BASE(1)
    INVERT_STEP = 256*100+0
    ENCODER_RATIO(1, 1)

    '方向
    BASE(2)
    INVERT_STEP = 256*100+0
    ENCODER_RATIO(1, 1)

    WA(100)
    '? "控制器报警清除完成"
    DATUM(0) '清除所有轴的错误状态
    WA(1000)


    ?"轴配置完成"
END SUB
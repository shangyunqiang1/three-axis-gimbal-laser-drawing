'Startup.bas是系统自动生成的，建议用户不要修改文件内容。
'控制器最大轴数
GLOBAL CONST Control_MaxAxis = 16
'槽位数
GLOBAL CONST Bus_MaxSlot = 1

'总线初始化是否成功
GLOBAL ECAT_InitEnable
ECAT_InitEnable = 0

'每个槽位的节点数
GLOBAL Slot_NodeNum(Bus_MaxSlot)
Slot_NodeNum(0) = 3

'等待驱动器上电
WA(3000)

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

?"总线通讯周期：", SERVO_PERIOD, "us"
ECAT_Init() '总线初始化

'用户插入内容


END

'/*************************************************************
'Description: //总线初始化
'Input:       //
'Output:      //
'Return:      //
'*************************************************************/
GLOBAL SUB ECAT_Init()
    LOCAL MaxScanTimes, ScanReturn '最大扫描次数、扫描结果
    MaxScanTimes = 3
    LOCAL Drive_Vender, Drive_Device, Drive_Alias '驱动厂商编号、驱动设备编号、驱动设备拨码ID

    SLOT_STOP(0)
    WA(200)

    MaxScanTimes = 3
    ScanReturn = 0
    FOR Fori = 1 TO MaxScanTimes
        SLOT_SCAN(0)
        IF RETURN THEN
            ?"总线扫描成功，连接设备数：", NODE_COUNT(0)
            ScanReturn = RETURN
            EXIT FOR
        ENDIF
    NEXT

    IF ScanReturn AND 3 = NODE_COUNT(0) THEN
        '配置有效的节点
        Drive_Vender = NODE_INFO(0, 0, 0) '读取驱动器厂商
        Drive_Device = NODE_INFO(0, 0, 1) '读取设备编号
        Drive_Alias = NODE_INFO(0, 0, 3) '读取设备拨码ID

        '根据用户配置
        AXIS_ADDRESS(0) = 0 + 0 + 1 '映射轴号
        ATYPE(0) = 65 '设置控制模式 65-位置 66-速度 67-转矩
        DRIVE_PROFILE(0) = 0 '驱动器PDO设置，-1时为自定义PDO
        DISABLE_GROUP(0) '每轴单独分组

        DRIVE_IO(0) = 0 '设置DRIVE_IO起始地址

        SDO_WRITE(0, 0, $1c12, $0, 5, $0) 'clear pdo 0x1c12 entry
        WA(20)
        SDO_WRITE(0, 0, $1c13, $0, 5, $0) 'clear pdo 0x1c13 entry
        WA(20)
        SDO_WRITE(0, 0, $1c13, $1, 6, $1b01) 'download pdo 0x1c13 index
        WA(20)
        SDO_WRITE(0, 0, $1c12, $1, 6, $1701) 'download pdo 0x1c12 index
        WA(20)
        SDO_WRITE(0, 0, $1c12, $0, 5, $1) 'download pdo 0x1c12 count
        WA(20)
        SDO_WRITE(0, 0, $1c13, $0, 5, $1) 'download pdo 0x1c13 count
        WA(20)
        SDO_WRITE(0, 0, $6060, $0, 5, $8) 'Modes of operation
        WA(20)

        '配置有效的节点
        Drive_Vender = NODE_INFO(0, 1, 0) '读取驱动器厂商
        Drive_Device = NODE_INFO(0, 1, 1) '读取设备编号
        Drive_Alias = NODE_INFO(0, 1, 3) '读取设备拨码ID

        '根据用户配置
        AXIS_ADDRESS(1) = 0 + 1 + 1 '映射轴号
        ATYPE(1) = 65 '设置控制模式 65-位置 66-速度 67-转矩
        DRIVE_PROFILE(1) = 0 '驱动器PDO设置，-1时为自定义PDO
        DISABLE_GROUP(1) '每轴单独分组

        DRIVE_IO(1) = 48 '设置DRIVE_IO起始地址

        SDO_WRITE(0, 1, $1c12, $0, 5, $0) 'clear pdo 0x1c12 entry
        WA(20)
        SDO_WRITE(0, 1, $1c13, $0, 5, $0) 'clear pdo 0x1c13 entry
        WA(20)
        SDO_WRITE(0, 1, $1c13, $1, 6, $1b01) 'download pdo 0x1c13 index
        WA(20)
        SDO_WRITE(0, 1, $1c12, $1, 6, $1701) 'download pdo 0x1c12 index
        WA(20)
        SDO_WRITE(0, 1, $1c12, $0, 5, $1) 'download pdo 0x1c12 count
        WA(20)
        SDO_WRITE(0, 1, $1c13, $0, 5, $1) 'download pdo 0x1c13 count
        WA(20)
        SDO_WRITE(0, 1, $6060, $0, 5, $8) 'Modes of operation
        WA(20)

        '配置有效的节点
        Drive_Vender = NODE_INFO(0, 2, 0) '读取驱动器厂商
        Drive_Device = NODE_INFO(0, 2, 1) '读取设备编号
        Drive_Alias = NODE_INFO(0, 2, 3) '读取设备拨码ID

        '根据用户配置
        AXIS_ADDRESS(2) = 0 + 2 + 1 '映射轴号
        ATYPE(2) = 65 '设置控制模式 65-位置 66-速度 67-转矩
        DRIVE_PROFILE(2) = 0 '驱动器PDO设置，-1时为自定义PDO
        DISABLE_GROUP(2) '每轴单独分组

        DRIVE_IO(2) = 48 '设置DRIVE_IO起始地址

        SDO_WRITE(0, 2, $1c12, $0, 5, $0) 'clear pdo 0x1c12 entry
        WA(20)
        SDO_WRITE(0, 2, $1c13, $0, 5, $0) 'clear pdo 0x1c13 entry
        WA(20)
        SDO_WRITE(0, 2, $1c13, $1, 6, $1b01) 'download pdo 0x1c13 index
        WA(20)
        SDO_WRITE(0, 2, $1c12, $1, 6, $1701) 'download pdo 0x1c12 index
        WA(20)
        SDO_WRITE(0, 2, $1c12, $0, 5, $1) 'download pdo 0x1c12 count
        WA(20)
        SDO_WRITE(0, 2, $1c13, $0, 5, $1) 'download pdo 0x1c13 count
        WA(20)
        SDO_WRITE(0, 2, $6060, $0, 5, $8) 'Modes of operation
        WA(20)

        WA(100)
        SLOT_START(0, 4) '启动
        WA(3000)
        SLOT_START(0, 8) '启动
        WA(3000)
        IF RETURN THEN
            '设置各个轴的轴参数及负极限、正极限、原点、伺服报警IN编号及是否反转
            BASE(0, 1, 2)
            UNITS = 1000.000, 1000.000, 1000.000
            SPEED = 575.000, 180.000, 180.000
            ACCEL = 5000.000, 1800.000, 1800.000
            DECEL = 5000.000, 1800.000, 1800.000
            SRAMP = 20.000, 20.000, 20.000
            FS_LIMIT = 150.000, 38.000, 25.000
            RS_LIMIT = -2.000, -38.000, -25.000
            REV_IN = -1, -1, -1
            FWD_IN = -1, -1, -1
            DATUM_IN = -1, -1, -1
            ALM_IN = -1, -1, -1
            AXISEMG_IN = -1, -1, -1

            '方向
            BASE(0)
            STEP_RATIO(1, 1)
            ENCODER_RATIO(1, 1)
            DRIVE_CLEAR(0) '清除报警
            WA(10)
            DRIVE_CONTROLWORD(0) = 128 '伺服错误清除
            WA(10)
            DRIVE_CONTROLWORD(0) = 6 '伺服shutdown
            WA(10)
            DRIVE_CONTROLWORD(0) = 15 '伺服fault reset
            WA(10)
			
			'BACKLASH(1,0.2)

            '方向
            BASE(1)
            STEP_RATIO(1, 1)
            ENCODER_RATIO(1, 1)
            DRIVE_CLEAR(0) '清除报警
            WA(10)
            DRIVE_CONTROLWORD(1) = 128 '伺服错误清除
            WA(10)
            DRIVE_CONTROLWORD(1) = 6 '伺服shutdown
            WA(10)
            DRIVE_CONTROLWORD(1) = 15 '伺服fault reset
            WA(10)
			
			'BACKLASH(1,0.1)

            '方向
            BASE(2)
            STEP_RATIO(1, 1)
            ENCODER_RATIO(1, 1)
            DRIVE_CLEAR(0) '清除报警
            WA(10)
            DRIVE_CONTROLWORD(2) = 128 '伺服错误清除
            WA(10)
            DRIVE_CONTROLWORD(2) = 6 '伺服shutdown
            WA(10)
            DRIVE_CONTROLWORD(2) = 15 '伺服fault reset
            WA(10)

            WA(100)
            '? "控制器报警清除完成"
            DATUM(0) '清除所有轴的错误状态
            WA(1000)
			'BACKLASH(1,0.1)

            '?"开始伺服使能"
            WDOG = 1
            BASE(0, 1, 2)
            AXIS_ENABLE = 1, 1, 1
            WA(200)

            IF 0 = READ_BIT2(2, DRIVE_STATUS(0)) THEN
                ?"轴0使能失败"
            ENDIF
            IF 0 <> READ_BIT2(2, AXISSTATUS(0)) OR 0 <> READ_BIT2(3, AXISSTATUS(0)) THEN
                ?"轴0状态异常"
            ENDIF
            IF 0 = READ_BIT2(2, DRIVE_STATUS(1)) THEN
                ?"轴1使能失败"
            ENDIF
            IF 0 <> READ_BIT2(2, AXISSTATUS(1)) OR 0 <> READ_BIT2(3, AXISSTATUS(1)) THEN
                ?"轴1状态异常"
            ENDIF
            IF 0 = READ_BIT2(2, DRIVE_STATUS(2)) THEN
                ?"轴2使能失败"
            ENDIF
            IF 0 <> READ_BIT2(2, AXISSTATUS(2)) OR 0 <> READ_BIT2(3, AXISSTATUS(2)) THEN
                ?"轴2状态异常"
            ENDIF

            ?"总线配置完成"
            ECAT_InitEnable = 1
        ELSE
            ?"ERROR: 总线启动失败！"
        ENDIF
    ELSE
        ?"节点数量不正确"
    ENDIF

END SUB


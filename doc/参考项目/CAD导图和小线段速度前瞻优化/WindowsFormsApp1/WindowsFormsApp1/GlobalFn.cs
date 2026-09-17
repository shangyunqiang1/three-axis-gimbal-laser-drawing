using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace WindowsFormsApp1
{
    internal class GlobalFn
    {
        private static GlobalFn m_Instance;
        private static readonly object locker = new object();
        public static GlobalFn GetInstance()
        {
            if (m_Instance == null)
            {
                lock (locker)
                {
                    m_Instance = new GlobalFn();
                }
            }
            return m_Instance;
        }

        public ZmotionCard m_ZmotionCard = new ZmotionCard();       //正运动板卡
        public ZCadFn m_ZCad = new ZCadFn();        //正运动Cad库
    }
}

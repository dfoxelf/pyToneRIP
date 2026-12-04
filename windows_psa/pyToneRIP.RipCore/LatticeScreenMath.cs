// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
namespace pyToneRIP.RipCore
{
    // Independent implementation of Chen et al., IEEE TIP 25(4), 2016,
    // DOI 10.1109/TIP.2016.2523428, equations 18-47. Column-vector convention:
    // physical frequency matrix = basis * coefficient matrix.
    internal static class LatticeScreenMath
    {
        internal struct Coefficient
        {
            // The two columns in basis coordinates are (A,B) and (C,D).
            internal int A,B,C,D;
            internal Coefficient(int a,int b,int c,int d){A=a;B=b;C=c;D=d;}
            internal long Determinant=>checked((long)A*D-(long)B*C);
        }
        internal sealed class Fraction
        {
            internal readonly BigInteger Numerator,Denominator;
            internal Fraction(BigInteger p,BigInteger q)
            {
                if(q==0)throw new ArgumentException("A rational denominator cannot be zero.");
                if(q<0){p=-p;q=-q;}var g=BigInteger.GreatestCommonDivisor(p,q);Numerator=p/g;Denominator=q/g;
            }
            public override string ToString()=>Denominator==1?Numerator.ToString():Numerator+"/"+Denominator;
        }
        internal sealed class Geometry
        {
            internal double Fx,Fy,Gx,Gy,FirstFrequency,SecondFrequency,Angle,AngleDeviation;
            internal double N11,N12,N21,N22;
        }
        internal sealed class Symmetry
        {
            internal double Interscreen=1,Intrascreen=1,AngleDeviation;
        }
        internal sealed class RoundCell
        {
            private double ax,ay,bx,by,norm,dot,cross,perpendicular;
            internal RoundCell(double ax,double ay,double bx,double by)
            {
                if(ax*by-ay*bx==0)throw new ArgumentException("Singular round-dot cell.");
                for(;;)
                {
                    if(ax*ax+ay*ay>bx*bx+by*by){double t=ax;ax=bx;bx=t;t=ay;ay=by;by=t;}
                    double q=Math.Round((ax*bx+ay*by)/(ax*ax+ay*ay));if(q==0)break;bx-=q*ax;by-=q*ay;
                }
                this.ax=ax;this.ay=ay;this.bx=bx;this.by=by;norm=ax*ax+ay*ay;dot=ax*bx+ay*by;cross=ax*by-ay*bx;perpendicular=cross*cross/norm;
            }
            internal double Distance(double x,double y)
            {
                double centre=(ax*y-ay*x)/cross,k=Math.Round(centre);
                double n=Math.Round((x*ax+y*ay-k*dot)/norm);
                double dx=x-k*bx-n*ax,dy=y-k*by-n*ay,best=dx*dx+dy*dy;
                double radius=Math.Sqrt(best/perpendicular);
                // Exact finite 2-D closest-point search after Gauss reduction.
                // A fixed 3x3 neighborhood is insufficient for oblique cells.
                long first=checked((long)Math.Ceiling(centre-radius-1e-10)),last=checked((long)Math.Floor(centre+radius+1e-10));
                for(long b=first;b<=last;b++)
                {
                    n=Math.Round((x*ax+y*ay-b*dot)/norm);dx=x-b*bx-n*ax;dy=y-b*by-n*ay;best=Math.Min(best,dx*dx+dy*dy);
                }
                return best;
            }
        }
        internal static Geometry Evaluate(double bx,double by,double gx,double gy,Coefficient c,double dpiX,double dpiY)
        {
            double x=c.A*bx+c.B*gx,y=c.A*by+c.B*gy,u=c.C*bx+c.D*gx,v=c.C*by+c.D*gy;
            double f=Math.Sqrt(x*x+y*y),g=Math.Sqrt(u*u+v*v),det=x*v-y*u;
            if(det==0 || f==0 || g==0)throw new ArgumentException("A screen must have two independent frequency vectors.");
            return new Geometry {Fx=x,Fy=y,Gx=u,Gy=v,FirstFrequency=f,SecondFrequency=g,
                Angle=(Math.Atan2(y,x)*180/Math.PI%180+180)%180,
                AngleDeviation=Math.Abs(Math.Asin(Math.Max(-1,Math.Min(1,(x*u+y*v)/(f*g))))*180/Math.PI),
                N11=dpiX*v/det,N12=-dpiX*y/det,N21=-dpiY*u/det,N22=dpiY*x/det};
        }
        internal static Symmetry Measure(IList<Geometry> screens)
        {
            var r=new Symmetry();
            for(int i=0;i<screens.Count;i++)
            {
                var s=screens[i];r.Intrascreen=Math.Max(r.Intrascreen,Math.Max(s.FirstFrequency/s.SecondFrequency,s.SecondFrequency/s.FirstFrequency));
                r.AngleDeviation=Math.Max(r.AngleDeviation,s.AngleDeviation);
                for(int j=0;j<i;j++)
                {
                    var t=screens[j];double min=Math.Min(Math.Min(s.FirstFrequency,s.SecondFrequency),Math.Min(t.FirstFrequency,t.SecondFrequency));
                    double max=Math.Max(Math.Max(s.FirstFrequency,s.SecondFrequency),Math.Max(t.FirstFrequency,t.SecondFrequency));
                    // Eq. 26 compares different screens, not the two axes of one screen.
                    r.Interscreen=Math.Max(r.Interscreen,Math.Max(Math.Max(s.FirstFrequency/t.FirstFrequency,s.FirstFrequency/t.SecondFrequency),Math.Max(s.SecondFrequency/t.FirstFrequency,s.SecondFrequency/t.SecondFrequency)));
                    r.Interscreen=Math.Max(r.Interscreen,Math.Max(Math.Max(t.FirstFrequency/s.FirstFrequency,t.FirstFrequency/s.SecondFrequency),Math.Max(t.SecondFrequency/s.FirstFrequency,t.SecondFrequency/s.SecondFrequency)));
                    if(min<=0 || max<=0)throw new ArgumentException("Invalid screen frequency.");
                }
            }
            return r;
        }
        internal static double Shortest(double ax,double ay,double bx,double by)
        {
            if(ax*by-ay*bx==0)throw new ArgumentException("The spectral basis is singular.");
            // Gauss reduction is exact for the 2-D shortest-vector problem, and
            // also handles oblique bases where checking just b1,b2,b1+-b2 fails.
            for(;;)
            {
                if(ax*ax+ay*ay>bx*bx+by*by){double t=ax;ax=bx;bx=t;t=ay;ay=by;by=t;}
                double q=Math.Round((ax*bx+ay*by)/(ax*ax+ay*ay));
                if(q==0)return Math.Sqrt(ax*ax+ay*ay);bx-=q*ax;by-=q*ay;
            }
        }
        internal static Fraction MinimumRegularScale(IEnumerable<Coefficient> coefficients)
        {
            // Eqs. 39-46, rational arithmetic; no floating rounding of periods.
            var result=new Fraction(1,1);bool any=false;
            foreach(var c in coefficients)
            {
                if(c.Determinant==0)throw new ArgumentException("Singular coefficient matrix.");
                BigInteger lcm=1,gcd=0;
                foreach(long n in new long[]{c.D,-c.C,-c.B,c.A})
                {
                    var f=new Fraction(n,c.Determinant);lcm=Lcm(lcm,f.Denominator);gcd=BigInteger.GreatestCommonDivisor(gcd,BigInteger.Abs(f.Numerator));
                }
                var scale=new Fraction(lcm,gcd);
                result=any?new Fraction(Lcm(result.Numerator,scale.Numerator),BigInteger.GreatestCommonDivisor(result.Denominator,scale.Denominator)):scale;any=true;
            }
            return result;
        }
        private static BigInteger Lcm(BigInteger a,BigInteger b)=>BigInteger.Abs(a/BigInteger.GreatestCommonDivisor(a,b)*b);
        internal static bool MeetsCutoff(int n11,int n12,int n21,int n22,int dx,int dy,double cutoff)
        {
            // Integer reciprocal numerators / det(N). Exact 2-D reduction and
            // comparison with the actual binary double supplied by the user.
            // A tolerance must never silently move the guaranteed bound below fc.
            BigInteger det=(BigInteger)n11*n22-(BigInteger)n12*n21;
            if(det<=0 || cutoff<=0 || double.IsNaN(cutoff) || double.IsInfinity(cutoff))return false;
            BigInteger ax=(BigInteger)n22*dx,ay=-(BigInteger)n12*dy,bx=-(BigInteger)n21*dx,by=(BigInteger)n11*dy;
            BigInteger norm;
            for(;;)
            {
                if(ax*ax+ay*ay>bx*bx+by*by){var x=ax;ax=bx;bx=x;x=ay;ay=by;by=x;}
                norm=ax*ax+ay*ay;var dot=ax*bx+ay*by;BigInteger remainder;
                var q=BigInteger.DivRem(dot,norm,out remainder);
                if(BigInteger.Abs(remainder)*2>norm)q+=dot.Sign;
                if(q==0)break;bx-=q*ax;by-=q*ay;
            }
            long bits=BitConverter.DoubleToInt64Bits(cutoff);int exponent=(int)((bits>>52)&2047);
            BigInteger numerator=bits&0x000fffffffffffffL;
            int shift=exponent==0?-1074:exponent-1023-52;
            if(exponent!=0)numerator+=BigInteger.One<<52;
            BigInteger denominator=1;if(shift>=0)numerator<<=shift;else denominator<<=-shift;
            return norm*denominator*denominator>=numerator*numerator*det*det;
        }
        internal static bool Regular(int n11,int n12,int n21,int n22,Coefficient c)
        {
            long d=c.Determinant;if(d==0)return false;
            return ((long)n11*c.D-(long)n12*c.C)%d==0 && (-(long)n11*c.B+(long)n12*c.A)%d==0
                && ((long)n21*c.D-(long)n22*c.C)%d==0 && (-(long)n21*c.B+(long)n22*c.A)%d==0;
        }
        internal static BigInteger RegularRefinement(int n11,int n12,int n21,int n22,IEnumerable<Coefficient> coefficients)
        {
            BigInteger multiplier=1;
            foreach(var c in coefficients)
            {
                var entries=new[]{(BigInteger)n11*c.D-(BigInteger)n12*c.C,-(BigInteger)n11*c.B+(BigInteger)n12*c.A,
                    (BigInteger)n21*c.D-(BigInteger)n22*c.C,-(BigInteger)n21*c.B+(BigInteger)n22*c.A};
                foreach(var entry in entries)multiplier=Lcm(multiplier,new Fraction(entry,c.Determinant).Denominator);
            }
            return multiplier;
        }
        internal static Coefficient[] Published(string id)
        {
            int[][] vectors;
            if(id=="octagon_6")vectors=new[]{new[]{1,3},new[]{3,1},new[]{3,0},new[]{2,2},new[]{2,1},new[]{1,2}};
            else if(id=="square_7")vectors=new[]{new[]{2,1},new[]{1,2},new[]{2,0},new[]{2,2},new[]{1,3},new[]{3,1},new[]{3,2}};
            else if(id=="diamond_6")vectors=new[]{new[]{2,1},new[]{2,-1},new[]{2,-2},new[]{2,0},new[]{3,-1},new[]{3,1}};
            else throw new ArgumentException("Unknown published lattice screen set.");
            return vectors.Select(p=>new Coefficient(p[0],p[1],-p[1],p[0])).ToArray();
        }
    }
}
